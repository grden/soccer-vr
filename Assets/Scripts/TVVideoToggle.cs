using UnityEngine;
using UnityEngine.Video;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[RequireComponent(typeof(Collider))]
[RequireComponent(typeof(VideoPlayer))]
[RequireComponent(typeof(XRSimpleInteractable))]
public sealed class TVVideoToggle : MonoBehaviour
{
    [SerializeField] VideoPlayer videoPlayer;
    [SerializeField] Renderer screenRenderer;
    [SerializeField] string targetMaterialProperty = "_BaseMap";
    [SerializeField] Color idleScreenTint = Color.black;
    [SerializeField] Color playingScreenTint = Color.white;
    [SerializeField] Transform keyboardFallbackRayOrigin;
    [SerializeField] float keyboardFallbackRayDistance = 20f;

    XRSimpleInteractable interactable;
    Transform resolvedFallbackRayOrigin;
    float lastToggleTime = -1f;

    void Awake()
    {
        interactable = GetComponent<XRSimpleInteractable>();

        if (videoPlayer == null)
            videoPlayer = GetComponent<VideoPlayer>();

        if (screenRenderer == null)
            screenRenderer = GetComponent<Renderer>();

        resolvedFallbackRayOrigin = keyboardFallbackRayOrigin != null
            ? keyboardFallbackRayOrigin
            : Camera.main != null ? Camera.main.transform : null;

        ConfigureVideoPlayer();
        SetScreenTint(idleScreenTint);
    }

    void OnEnable()
    {
        if (interactable != null)
            interactable.selectEntered.AddListener(OnSelectEntered);
    }

    void OnDisable()
    {
        if (interactable != null)
            interactable.selectEntered.RemoveListener(OnSelectEntered);
    }

    void Update()
    {
#if ENABLE_INPUT_SYSTEM
        if (WasKeyboardFallbackPressed() && IsFallbackRayPointingAtScreen())
            TogglePlayback();
#endif
    }

    public void TogglePlayback()
    {
        if (videoPlayer == null)
            return;

        if (Time.unscaledTime - lastToggleTime < 0.15f)
            return;

        lastToggleTime = Time.unscaledTime;

        if (videoPlayer.isPlaying)
        {
            videoPlayer.Pause();
            return;
        }

        SetScreenTint(playingScreenTint);
        videoPlayer.Play();
    }

    void ConfigureVideoPlayer()
    {
        if (videoPlayer == null)
            return;

        videoPlayer.playOnAwake = false;
        videoPlayer.isLooping = true;
        videoPlayer.waitForFirstFrame = true;

        if (screenRenderer == null)
            return;

        videoPlayer.renderMode = VideoRenderMode.MaterialOverride;
        videoPlayer.targetMaterialRenderer = screenRenderer;
        videoPlayer.targetMaterialProperty = targetMaterialProperty;
    }

    void SetScreenTint(Color color)
    {
        if (screenRenderer == null)
            return;

        var screenMaterial = screenRenderer.material;
        if (screenMaterial.HasProperty("_BaseColor"))
            screenMaterial.SetColor("_BaseColor", color);

        if (screenMaterial.HasProperty("_Color"))
            screenMaterial.SetColor("_Color", color);
    }

#if ENABLE_INPUT_SYSTEM
    bool WasKeyboardFallbackPressed()
    {
        var keyboard = Keyboard.current;
        return keyboard != null
            && (keyboard.tKey.wasPressedThisFrame || keyboard.gKey.wasPressedThisFrame);
    }

    bool IsFallbackRayPointingAtScreen()
    {
        var origin = ResolveFallbackRayOrigin();
        if (origin == null)
            return false;

        if (!Physics.Raycast(origin.position, origin.forward, out var hit, keyboardFallbackRayDistance, ~0, QueryTriggerInteraction.Collide))
            return false;

        return hit.collider != null && hit.collider.transform.IsChildOf(transform);
    }

    Transform ResolveFallbackRayOrigin()
    {
        if (keyboardFallbackRayOrigin != null)
            return keyboardFallbackRayOrigin;

        return resolvedFallbackRayOrigin;
    }
#endif

    void OnSelectEntered(SelectEnterEventArgs args)
    {
        TogglePlayback();
    }
}
