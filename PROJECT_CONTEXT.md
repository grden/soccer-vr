# PROJECT_CONTEXT.md

Shared repository context for coding agents working in this project.

## Project Overview

VR 거실 환경에서 축구 경기를 시청하며 AI 아바타와 대화하는 몰입형 VR 앱. 경기 이벤트를 실시간으로 분석하고, 열정적인 팬 페르소나로 파인튜닝된 LLM이 응답한다. 목표는 실제 친구와 함께 직관하는 것 같은 경험을 제공하는 것.

- **Unity**: 6000.4.2f1
- **Target Platform**: Android (Meta Quest)
- **Render Pipeline**: URP (`com.unity.render-pipelines.universal` 17.4.0)

## Architecture

### AI Pipeline (Mic -> STT -> LLM -> TTS -> Avatar)

```text
Microphone
  -> VoiceInputManager (16kHz float32 PCM, 100ms chunks)
     -> WebSocket ws://127.0.0.1:5001/stt  <- Python STT server
        -> Qwen3-ASR 1.7B + Silero VAD (mlx-qwen3-asr)
           -> STT text response
              -> LLMManager.SendMessage(text)
                 -> HTTPS (ngrok) -> vLLM server (desktop 4060 Ti)
                    -> OpenAI-compatible API (/v1/models, /v1/chat/completions)
                       -> TTS -> Avatar (not implemented yet)
```

### Main Scripts (`Assets/Scripts/`)

**`LLMManager.cs`**
- Calls `/v1/models` in `Start()` to auto-detect and cache the running model ID
- `SendMessage(string)` is the public API used by external callers such as `VoiceInputManager`
- If called before model detection completes, waits up to 30 seconds before sending
- `serverUrl` is configured in the Inspector and must include the `ngrok-skip-browser-warning` header
- No conversation history yet; current behavior is single request / single response

**`VoiceInputManager.cs`**
- Uses a manual WebSocket implementation over `System.Net.Sockets.TcpClient` because of the macOS Mono `ClientWebSocket` bug
- Splits microphone audio into 100ms chunks and streams them as WebSocket binary frames
- Supports temporary mic mute during TTS playback via `IsTTSPlaying = true`
- Accepts both `{"text":"..."}` JSON and plain text responses from the STT server
- Uses `ConcurrentQueue` so STT results are processed safely on the `Update()` thread

## Scene Layout (`LivingRoom`)

- **VR Player**: XR Origin based setup using XR Interaction Toolkit and OpenXR
- **AvatarPosition**: To the right of the sofa, reserved for the AI avatar
- **Furniture**: TV, Sofa, CoffeeTable, Lamp using the PandazoleHome asset
- **Materials**: `Assets/Materials/` contains separate room materials (wall/floor/ceiling) and TV materials

## Key Packages

| Package | Purpose |
|---|---|
| `com.unity.xr.interaction.toolkit` 3.2.1 | VR interaction, hand controllers, teleport |
| `com.unity.xr.openxr` 1.16.1 | Meta Quest runtime |
| `com.unity.inputsystem` 1.19.0 | Input handling via `InputSystem_Actions.inputactions` |
| `com.endel.nativewebsocket` | WebSocket package, currently unused |
| `com.coplaydev.unity-mcp` | Agent <-> Unity Editor integration via MCP |

## External Services

| Service | Address | Notes |
|---|---|---|
| STT server | `ws://127.0.0.1:5001/stt` | Local Python server, receives float32 PCM |
| LLM server | ngrok HTTPS URL set in Inspector | vLLM, OpenAI-compatible API |
| TTS | TBD | Not implemented |

The ngrok URL changes whenever the server restarts, so update the `serverUrl` field on `LLMManager` in the Inspector.

## Planned Features

- Add conversation history management to `LLMManager`
- Detect football match events and inject them into the LLM context
- Integrate TTS plus avatar lip sync and animation
- Implement the AI avatar visually at `AvatarPosition`
