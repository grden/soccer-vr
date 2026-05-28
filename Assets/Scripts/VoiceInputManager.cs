using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// 마이크 → WebSocket STT 서버 → LLMManager 파이프라인
/// System.Net.Sockets.TcpClient로 WebSocket 직접 구현 (macOS Mono 버그 우회)
/// TTS 재생 중엔 IsTTSPlaying = true 로 설정하면 마이크 자동 음소거
/// </summary>
public class VoiceInputManager : MonoBehaviour
{
    [Header("STT Server")]
    [SerializeField] private string sttHost = "127.0.0.1";
    [SerializeField] private int    sttPort = 5001;
    [SerializeField] private string sttPath = "/stt";

    [Header("Audio")]
    [SerializeField] private int   sampleRate      = 16000;
    [SerializeField] private float chunkIntervalSec = 0.1f;

    [Header("References")]
    [SerializeField] private LLMManager llmManager;

    public bool IsTTSPlaying { get; set; } = false;

    // ── 내부 상태 ───────────────────────────────────────────

    private TcpClient     _tcp;
    private NetworkStream _netStream;
    private CancellationTokenSource _cts;
    private bool _wsConnected;

    private AudioClip _micClip;
    private string    _micDevice;
    private int       _lastSamplePos;
    private bool      _isCapturing;

    private const int MicBufferSec = 10;

    private readonly ConcurrentQueue<string> _sttQueue = new();

    // ── Unity 생명주기 ──────────────────────────────────────

    private void Start()
    {
        if (llmManager == null)
            llmManager = FindObjectOfType<LLMManager>();
        if (llmManager == null)
            Debug.LogError("[VoiceInputManager] LLMManager를 찾을 수 없습니다.");

        StartCoroutine(ConnectAndCapture());
    }

    private void Update()
    {
        while (_sttQueue.TryDequeue(out string text))
            OnSttResult(text);
    }

    private void OnDestroy()
    {
        _isCapturing = false;
        _cts?.Cancel();
        try { _netStream?.Close(); } catch { }
        try { _tcp?.Close(); }       catch { }
        StopMicrophone();
    }

    // ── 초기화 흐름 ─────────────────────────────────────────

    private IEnumerator ConnectAndCapture()
    {
        yield return StartCoroutine(ConnectWebSocket());

        if (!_wsConnected)
        {
            Debug.LogError("[VoiceInputManager] WebSocket 연결 실패 — STT 비활성화");
            yield break;
        }

        StartMicrophone();

        if (_isCapturing)
            yield return StartCoroutine(AudioStreamLoop());
    }

    // ── WebSocket (raw TCP) ─────────────────────────────────

    private IEnumerator ConnectWebSocket()
    {
        _cts = new CancellationTokenSource();
        _tcp = new TcpClient();

        Debug.Log($"[VoiceInputManager] TCP 연결 중: {sttHost}:{sttPort}");

        // 1) TCP 연결
        var connectTask = Task.Run(() => _tcp.Connect(sttHost, sttPort));
        yield return new WaitUntil(() => connectTask.IsCompleted);

        if (connectTask.IsFaulted)
        {
            Debug.LogError($"[VoiceInputManager] TCP 연결 실패: {connectTask.Exception?.GetBaseException().Message}");
            yield break;
        }

        _netStream = _tcp.GetStream();

        // 2) HTTP Upgrade 요청
        string wsKey      = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        string upgradeReq =
            $"GET {sttPath} HTTP/1.1\r\n" +
            $"Host: {sttHost}:{sttPort}\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Key: {wsKey}\r\n" +
            "Sec-WebSocket-Version: 13\r\n\r\n";

        byte[] upgradeBytes = Encoding.ASCII.GetBytes(upgradeReq);
        var writeTask = Task.Run(() => _netStream.Write(upgradeBytes, 0, upgradeBytes.Length));
        yield return new WaitUntil(() => writeTask.IsCompleted);

        // 3) HTTP 응답 (101 확인)
        var readTask = Task.Run(() => ReadUntilDoubleCRLF());
        yield return new WaitUntil(() => readTask.IsCompleted);

        if (readTask.IsFaulted)
        {
            Debug.LogError($"[VoiceInputManager] HTTP 응답 읽기 실패: {readTask.Exception?.GetBaseException().Message}");
            yield break;
        }

        string httpResp = readTask.Result;
        if (!httpResp.Contains("101"))
        {
            Debug.LogError($"[VoiceInputManager] WebSocket 업그레이드 실패:\n{httpResp}");
            yield break;
        }

        _wsConnected = true;
        Debug.Log("[VoiceInputManager] WebSocket 연결 성공 (raw TCP)");

        // 4) 수신 루프 시작
        _ = Task.Run(() => ReceiveLoop(_cts.Token));
    }

    private string ReadUntilDoubleCRLF()
    {
        var sb  = new StringBuilder();
        var buf = new byte[1];
        while (true)
        {
            int n = _netStream.Read(buf, 0, 1);
            if (n == 0) throw new IOException("연결 종료");
            sb.Append((char)buf[0]);
            if (sb.Length >= 4 && sb.ToString(sb.Length - 4, 4) == "\r\n\r\n")
                break;
        }
        return sb.ToString();
    }

    // ── WebSocket 프레임 수신 ───────────────────────────────

    private async Task ReceiveLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var (opcode, payload) = await ReadFrame(ct);

                if (opcode == 0x8) // Close
                {
                    Debug.Log("[VoiceInputManager] 서버가 WebSocket을 닫음");
                    break;
                }

                if (opcode == 0x9) // Ping → Pong 응답
                {
                    SendControlFrame(0x8A, payload); // 0x8A = FIN + pong(0x0A)
                    continue;
                }

                if (opcode == 0x1 || opcode == 0x2) // Text or Binary
                {
                    string text = Encoding.UTF8.GetString(payload).Trim();
                    if (!string.IsNullOrEmpty(text))
                        _sttQueue.Enqueue(text);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
                Debug.LogError($"[VoiceInputManager] 수신 오류: {e.Message}");
        }
    }

    private async Task<(byte opcode, byte[] payload)> ReadFrame(CancellationToken ct)
    {
        byte[] header = new byte[2];
        await ReadExact(header, 0, 2, ct);

        byte opcode    = (byte)(header[0] & 0x0F);
        bool hasMask   = (header[1] & 0x80) != 0;
        long payLen    = header[1] & 0x7F;

        if (payLen == 126)
        {
            byte[] ext = new byte[2];
            await ReadExact(ext, 0, 2, ct);
            payLen = (ext[0] << 8) | ext[1];
        }
        else if (payLen == 127)
        {
            byte[] ext = new byte[8];
            await ReadExact(ext, 0, 8, ct);
            payLen = 0;
            for (int i = 0; i < 8; i++) payLen = (payLen << 8) | ext[i];
        }

        byte[] maskKey = null;
        if (hasMask)
        {
            maskKey = new byte[4];
            await ReadExact(maskKey, 0, 4, ct);
        }

        byte[] payload = new byte[payLen];
        await ReadExact(payload, 0, (int)payLen, ct);

        if (hasMask)
            for (int i = 0; i < payload.Length; i++)
                payload[i] ^= maskKey[i % 4];

        return (opcode, payload);
    }

    private async Task ReadExact(byte[] buf, int offset, int count, CancellationToken ct)
    {
        int received = 0;
        while (received < count)
        {
            int n = await _netStream.ReadAsync(buf, offset + received, count - received, ct);
            if (n == 0) throw new IOException("연결 종료");
            received += n;
        }
    }

    // ── WebSocket 프레임 송신 ───────────────────────────────

    private void SendFrame(byte[] payload)
    {
        if (!_wsConnected || _netStream == null) return;

        // Client → Server: MASK 필수
        byte[] maskKey = new byte[4];
        new System.Random().NextBytes(maskKey);

        int   pLen    = payload.Length;
        byte[] frame;

        if (pLen <= 125)
        {
            frame    = new byte[6 + pLen];
            frame[0] = 0x82;                          // FIN=1, opcode=binary
            frame[1] = (byte)(0x80 | pLen);
            Array.Copy(maskKey, 0, frame, 2, 4);
            for (int i = 0; i < pLen; i++) frame[6 + i] = (byte)(payload[i] ^ maskKey[i % 4]);
        }
        else if (pLen <= 65535)
        {
            frame    = new byte[8 + pLen];
            frame[0] = 0x82;
            frame[1] = (byte)(0x80 | 126);
            frame[2] = (byte)(pLen >> 8);
            frame[3] = (byte)(pLen & 0xFF);
            Array.Copy(maskKey, 0, frame, 4, 4);
            for (int i = 0; i < pLen; i++) frame[8 + i] = (byte)(payload[i] ^ maskKey[i % 4]);
        }
        else
        {
            frame    = new byte[14 + pLen];
            frame[0] = 0x82;
            frame[1] = (byte)(0x80 | 127);
            for (int i = 0; i < 8; i++) frame[2 + i] = (byte)((long)pLen >> ((7 - i) * 8) & 0xFF);
            Array.Copy(maskKey, 0, frame, 10, 4);
            for (int i = 0; i < pLen; i++) frame[14 + i] = (byte)(payload[i] ^ maskKey[i % 4]);
        }

        try { _netStream.Write(frame, 0, frame.Length); }
        catch (Exception e)
        {
            if (!_cts.IsCancellationRequested)
                Debug.LogWarning($"[VoiceInputManager] 전송 오류: {e.Message}");
        }
    }

    /// <summary>Ping/Pong 등 제어 프레임 전송 (payload ≤ 125바이트)</summary>
    private void SendControlFrame(byte byte0, byte[] payload)
    {
        if (_netStream == null) return;

        byte[] maskKey = new byte[4];
        new System.Random().NextBytes(maskKey);
        int pLen = payload?.Length ?? 0;

        byte[] frame = new byte[6 + pLen];
        frame[0] = byte0;
        frame[1] = (byte)(0x80 | pLen);
        Array.Copy(maskKey, 0, frame, 2, 4);
        for (int i = 0; i < pLen; i++)
            frame[6 + i] = (byte)(payload[i] ^ maskKey[i % 4]);

        try { _netStream.Write(frame, 0, frame.Length); }
        catch { }
    }

    // ── 마이크 ──────────────────────────────────────────────

    private void StartMicrophone()
    {
        if (Microphone.devices.Length == 0) { Debug.LogError("[VoiceInputManager] 마이크 없음"); return; }

        _micDevice     = Microphone.devices[0];
        _micClip       = Microphone.Start(_micDevice, loop: true, MicBufferSec, sampleRate);
        _lastSamplePos = 0;
        _isCapturing   = true;
        Debug.Log($"[VoiceInputManager] 마이크 시작: {_micDevice} @ {sampleRate}Hz");
    }

    private void StopMicrophone()
    {
        if (!string.IsNullOrEmpty(_micDevice) && Microphone.IsRecording(_micDevice))
            Microphone.End(_micDevice);
    }

    // ── 오디오 스트리밍 루프 ────────────────────────────────

    private IEnumerator AudioStreamLoop()
    {
        yield return new WaitUntil(() => Microphone.GetPosition(_micDevice) > 0);

        var interval = new WaitForSeconds(chunkIntervalSec);

        while (_isCapturing && _wsConnected)
        {
            if (!IsTTSPlaying)
            {
                int curPos = Microphone.GetPosition(_micDevice);
                if (curPos != _lastSamplePos)
                {
                    float[] samples = ReadMicSamples(curPos);
                    if (samples.Length > 0)
                        SendFrame(FloatToFloat32Bytes(samples));
                }
            }
            yield return interval;
        }
    }

    private float[] ReadMicSamples(int curPos)
    {
        int total = _micClip.samples;
        float[] data;

        if (curPos > _lastSamplePos)
        {
            data = new float[curPos - _lastSamplePos];
            _micClip.GetData(data, _lastSamplePos);
        }
        else
        {
            int tailCount = total - _lastSamplePos;
            int headCount = curPos;
            data = new float[tailCount + headCount];
            if (tailCount > 0) { var t = new float[tailCount]; _micClip.GetData(t, _lastSamplePos); Array.Copy(t, 0, data, 0, tailCount); }
            if (headCount > 0) { var h = new float[headCount]; _micClip.GetData(h, 0);               Array.Copy(h, 0, data, tailCount, headCount); }
        }

        _lastSamplePos = curPos;
        return data;
    }

    private static byte[] FloatToFloat32Bytes(float[] samples)
    {
        byte[] bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    // ── STT 결과 처리 ───────────────────────────────────────

    [System.Serializable]
    private class SttResponse { public string text; }

    private void OnSttResult(string raw)
    {
        string text = raw;
        try
        {
            var parsed = JsonUtility.FromJson<SttResponse>(raw);
            if (parsed != null && !string.IsNullOrEmpty(parsed.text))
                text = parsed.text;
        }
        catch { }

        Debug.Log($"[VoiceInputManager] STT → \"{text}\"");
        llmManager?.SendMessage(text);
    }
}
