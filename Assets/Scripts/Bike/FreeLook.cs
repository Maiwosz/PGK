using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Rozglądanie się: przytrzymany PPM, gdy nic nie jest w ręce (kierownica, hak, pistolet), obraca kamerę ruchem myszy.
/// Po puszczeniu widok płynnie wraca do przodu. Dodawany automatycznie przez <see cref="BikeController"/>.
/// </summary>
public class FreeLook : MonoBehaviour
{
    [Tooltip("Obrót (stopnie) na piksel ruchu myszy.")]
    [SerializeField] float sensitivity = 0.15f;
    [Tooltip("Największy obrót w poziomie w każdą stronę (stopnie).")]
    [SerializeField, Range(0f, 180f)] float maxYaw = 160f;
    [Tooltip("Największy obrót w pionie w górę i w dół (stopnie).")]
    [SerializeField, Range(0f, 89f)] float maxPitch = 89f;
    [Tooltip("Jak szybko widok wraca po puszczeniu przycisku.")]
    [SerializeField] float returnSharpness = 12f;

    Camera cam;
    Quaternion restLocal;
    HandlebarSteering steering;
    GrapplingHook hook;
    Gun gun;
    Vector2 look;          // x = w prawo, y = w górę (stopnie)
    bool looking;

    void Start()
    {
        cam = GetComponentInChildren<Camera>();
        if (cam != null) restLocal = cam.transform.localRotation;
        steering = GetComponentInChildren<HandlebarSteering>();
        hook = FindFirstObjectByType<GrapplingHook>();
        gun = FindFirstObjectByType<Gun>();
    }

    bool HandsBusy => (steering != null && steering.IsGrabbed) || (hook != null && hook.IsGrabbed) || (gun != null && gun.IsGrabbed);

    // LateUpdate: po obrotach kamery od haka i pistoletu.
    void LateUpdate()
    {
        if (cam == null) return;
        var mouse = Mouse.current;
        bool paused = Time.timeScale == 0f || HudDraw.MissionOver();

        if (looking && (mouse == null || paused || !mouse.rightButton.isPressed || HandsBusy)) SetLooking(false);
        else if (!looking && mouse != null && !paused && mouse.rightButton.wasPressedThisFrame && !HandsBusy) SetLooking(true);
        if (paused) return;

        bool wasTurned = look != Vector2.zero;
        if (looking)
        {
            look += mouse.delta.ReadValue() * sensitivity;
            look.x = Mathf.Clamp(look.x, -maxYaw, maxYaw);
            look.y = Mathf.Clamp(look.y, -maxPitch, maxPitch);
        }
        else
        {
            look = Vector2.Lerp(look, Vector2.zero, 1f - Mathf.Exp(-returnSharpness * Time.deltaTime));
            if (look.sqrMagnitude < 0.01f) look = Vector2.zero;
        }
        // Przy zerowym obrocie nie ruszamy kamery (poza jedną klatką domknięcia powrotu) – należy do haka i pistoletu.
        if (look == Vector2.zero && !wasTurned) return;

        Transform t = cam.transform;
        Quaternion parentRot = t.parent != null ? t.parent.rotation : Quaternion.identity;
        Quaternion world = Quaternion.AngleAxis(look.x, transform.up) * (parentRot * restLocal) * Quaternion.Euler(-look.y, 0f, 0f);
        t.localRotation = Quaternion.Inverse(parentRot) * world;
    }

    void SetLooking(bool value)
    {
        looking = value;
        Cursor.lockState = value ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !value;
    }

    void OnDisable()
    {
        if (looking) SetLooking(false);
    }
}
