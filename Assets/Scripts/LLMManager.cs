using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class LLMManager : MonoBehaviour
{
    [Header("vLLM Server")]
    [SerializeField] private string serverUrl = "https://nonpecuniary-itinerantly-tom.ngrok-free.dev";

    private string _modelsEndpoint   => serverUrl + "/v1/models";
    private string _chatEndpoint     => serverUrl + "/v1/chat/completions";

    private string _modelId;

    // ── JSON 직렬화 클래스 ──────────────────────────────────

    [System.Serializable]
    private class ModelInfo
    {
        public string id;
    }

    [System.Serializable]
    private class ModelsResponse
    {
        public ModelInfo[] data;
    }

    [System.Serializable]
    private class ChatMessage
    {
        public string role;
        public string content;
    }

    [System.Serializable]
    private class ChatRequest
    {
        public string model;
        public ChatMessage[] messages;
    }

    [System.Serializable]
    private class ChatChoice
    {
        public ChatMessage message;
    }

    [System.Serializable]
    private class ChatResponse
    {
        public ChatChoice[] choices;
    }

    // ── Unity 생명주기 ──────────────────────────────────────

    private void Start()
    {
        StartCoroutine(DetectModelThenChat("안녕하세요"));
    }

    // ── 공개 API (VoiceInputManager 등 외부에서 호출) ───────

    /// <summary>모델이 준비되면 메시지를 전송합니다.</summary>
    public void SendMessage(string text)
    {
        StartCoroutine(WaitForModelThenSend(text));
    }

    private IEnumerator WaitForModelThenSend(string text)
    {
        // 모델 감지가 아직 안 됐으면 대기 (최대 30초)
        float elapsed = 0f;
        while (string.IsNullOrEmpty(_modelId) && elapsed < 30f)
        {
            yield return new WaitForSeconds(0.2f);
            elapsed += 0.2f;
        }

        if (string.IsNullOrEmpty(_modelId))
        {
            Debug.LogError("[LLMManager] SendMessage 실패: 모델 미감지 상태");
            yield break;
        }

        yield return StartCoroutine(SendChatMessage(text));
    }

    // ── 메인 흐름 ───────────────────────────────────────────

    private IEnumerator DetectModelThenChat(string userMessage)
    {
        // 1단계: 실행 중인 모델 자동 감지
        yield return StartCoroutine(FetchModelId());

        if (string.IsNullOrEmpty(_modelId))
        {
            Debug.LogError("[LLMManager] 모델 감지 실패. 서버 상태를 확인하세요.");
            yield break;
        }

        Debug.Log($"[LLMManager] 감지된 모델: {_modelId}");

        // 2단계: 채팅 요청
        yield return StartCoroutine(SendChatMessage(userMessage));
    }

    // ── /v1/models 호출 ─────────────────────────────────────

    private IEnumerator FetchModelId()
    {
        using var req = UnityWebRequest.Get(_modelsEndpoint);
        req.SetRequestHeader("ngrok-skip-browser-warning", "true");
        req.timeout = 15;

        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError($"[LLMManager] /v1/models 오류: {req.error}");
            yield break;
        }

        var response = JsonUtility.FromJson<ModelsResponse>(req.downloadHandler.text);
        if (response?.data != null && response.data.Length > 0)
            _modelId = response.data[0].id;
        else
            Debug.LogError($"[LLMManager] 모델 목록이 비어 있습니다. 응답: {req.downloadHandler.text}");
    }

    // ── /v1/chat/completions 호출 ───────────────────────────

    private IEnumerator SendChatMessage(string userMessage)
    {
        var payload = new ChatRequest
        {
            model = _modelId,
            messages = new[]
            {
                new ChatMessage { role = "user", content = userMessage }
            }
        };

        string json = JsonUtility.ToJson(payload);
        Debug.Log($"[LLMManager] 전송 → {userMessage}");

        using var req = new UnityWebRequest(_chatEndpoint, "POST");
        req.uploadHandler   = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        req.downloadHandler = new DownloadHandlerBuffer();
        req.SetRequestHeader("Content-Type", "application/json");
        req.SetRequestHeader("ngrok-skip-browser-warning", "true");
        req.timeout = 60;

        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError($"[LLMManager] 채팅 오류: {req.error}\n{req.downloadHandler.text}");
            yield break;
        }

        var response = JsonUtility.FromJson<ChatResponse>(req.downloadHandler.text);
        if (response?.choices != null && response.choices.Length > 0)
        {
            string reply = response.choices[0].message.content;
            Debug.Log($"[LLMManager] 응답 ← {reply}");
        }
        else
        {
            Debug.LogWarning($"[LLMManager] 응답 파싱 실패. 원문: {req.downloadHandler.text}");
        }
    }
}
