using UnityEngine;

/// <summary>
/// "Życie" rowerzysty jak w Call of Duty: trafienia obniżają je, po chwili bez obrażeń wraca samo. Stan widać tylko
/// po czerwonej winiecie i łuku wskazującym, skąd padł strzał. Spadek do zera nie zabija – przewraca rower
/// (trzeba wstać); po wstaniu przez moment nie można oberwać.
/// </summary>
public class PlayerHealth : MonoBehaviour
{
    [SerializeField] BikeController bike;
    [SerializeField] float maxHealth = 100f;
    [Tooltip("Czas (s) bez trafienia, po którym życie zaczyna wracać.")]
    [SerializeField] float regenDelay = 3.5f;
    [Tooltip("Tempo regeneracji (punkty/s).")]
    [SerializeField] float regenRate = 40f;
    [Tooltip("Nietykalność (s) po wstaniu z przewrócenia.")]
    [SerializeField] float standUpInvulnerability = 2f;

    float health;
    float lastHitTime = -99f;
    float invulnerableTimer;
    bool knockedDown;
    Vector3 lastHitFrom;
    Texture2D vignette;
    Camera cam;
    AudioSource audioSource;
    AudioClip hurtClip;

    public float Health01 => Mathf.Clamp01(health / maxHealth);
    public bool CanBeHit => bike != null && !bike.Fallen && !bike.ControlLocked && invulnerableTimer <= 0f;

    void Awake()
    {
        if (bike == null) bike = FindFirstObjectByType<BikeController>();
        health = maxHealth;
        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.spatialBlend = 0f;
        audioSource.playOnAwake = false;
        hurtClip = ProcAudio.Thud(0.18f);
    }

    void OnDestroy()
    {
        if (vignette != null) Destroy(vignette);
    }

    /// <summary>Stan początkowy (restart misji).</summary>
    public void ResetState()
    {
        health = maxHealth;
        lastHitTime = -99f;
        invulnerableTimer = 0f;
        knockedDown = false;
    }

    /// <summary>Trafienie z podanego miejsca; zwraca false, jeśli gracza nie dało się teraz zranić.</summary>
    public bool Hit(float damage, Vector3 from)
    {
        if (!CanBeHit) return false;
        health -= damage;
        lastHitTime = Time.time;
        lastHitFrom = from;
        audioSource.PlayOneShot(hurtClip, GameSettings.EffectsGain);
        if (health <= 0f)
        {
            health = 0f;
            knockedDown = true;
            bike.KnockDown("postrzał");
        }
        return true;
    }

    void Update()
    {
        if (bike == null) return;
        float dt = Time.deltaTime;
        if (knockedDown)
        {
            if (bike.Fallen) return;
            // Właśnie wstał: pełne życie i chwila oddechu.
            knockedDown = false;
            health = maxHealth;
            lastHitTime = -99f;
            invulnerableTimer = standUpInvulnerability;
            return;
        }
        invulnerableTimer = Mathf.Max(0f, invulnerableTimer - dt);
        if (Time.time - lastHitTime >= regenDelay) health = Mathf.MoveTowards(health, maxHealth, regenRate * dt);
    }

    void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || HudDraw.MissionOver()) return;
        float hurt = 1f - Health01;
        if (hurt <= 0.001f) return;
        if (vignette == null) vignette = BuildVignette();
        GUI.depth = 10;   // pod pozostałymi HUD-ami i menu

        float pulse = hurt > 0.6f ? 0.9f + 0.1f * Mathf.Sin(Time.time * 8f) : 1f;
        Color prev = GUI.color;
        GUI.color = new Color(0.75f, 0.02f, 0.02f, Mathf.Clamp01(hurt * 1.15f) * pulse);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), vignette, ScaleMode.StretchToFill, true);

        float since = Time.time - lastHitTime;
        if (since < 1.2f) DrawDirection(1f - since / 1.2f);
        GUI.color = prev;
    }

    /// <summary>Czerwony łuk wokół środka ekranu od strony, z której padło ostatnie trafienie.</summary>
    void DrawDirection(float alpha)
    {
        if (cam == null) cam = bike.GetComponentInChildren<Camera>();
        if (cam == null) return;
        Vector3 local = cam.transform.InverseTransformPoint(lastHitFrom);
        float angle = Mathf.Atan2(local.x, local.z);   // 0 = z przodu (góra ekranu), dodatni = z prawej
        float radius = Screen.height * 0.3f, size = Screen.height * 0.018f;
        GUI.color = new Color(1f, 0.15f, 0.1f, alpha);
        for (int i = -6; i <= 6; i++)
        {
            float a = angle + i * 4f * Mathf.Deg2Rad;
            float s = size * (1f - Mathf.Abs(i) / 9f);
            Vector2 p = new Vector2(Screen.width * 0.5f + Mathf.Sin(a) * radius, Screen.height * 0.5f - Mathf.Cos(a) * radius);
            GUI.DrawTexture(new Rect(p.x - s * 0.5f, p.y - s * 0.5f, s, s), Texture2D.whiteTexture);
        }
    }

    /// <summary>Przezroczysty środek, krycie rosnące ku brzegom ekranu.</summary>
    static Texture2D BuildVignette()
    {
        const int n = 128;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        var px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = x / (n - 1f) * 2f - 1f, dy = y / (n - 1f) * 2f - 1f;
                float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1.25f, Mathf.Sqrt(dx * dx + dy * dy)));
                px[y * n + x] = new Color(1f, 1f, 1f, a);
            }
        tex.SetPixels(px);
        tex.Apply();
        return tex;
    }
}
