using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Ogień gangsterów. Każdy ma niewidoczny dla gracza licznik ekspozycji (w sekundach): rośnie, dopóki widzi rowerzystę,
/// i powoli opada za osłoną. Poniżej progu nie strzela; po przekroczeniu pierwsze pociski chybiają (ostrzeżenie),
/// potem szansa trafienia rośnie z ekspozycją. Na dachu pociągu namierzają szybciej i trafiają wyraźnie częściej, a ruch
/// w bok tylko spowalnia licznik (slalom nie daje nietykalności). Poza dachem trafić mogą tylko kogoś, kto trzyma się blisko
/// i jedzie równo z pociągiem – inaczej strzelają na postrach. Skok / ściana / dash obniżają szansę trafienia.
/// Trafienie zakłóca też celowanie Big Smoke'a.
/// </summary>
public class GangsterFire : MonoBehaviour
{
    [SerializeField] BikeController bike;
    [SerializeField] PlayerHealth health;
    [SerializeField] AutoTurret turret;
    [SerializeField] TrainController train;
    [SerializeField] Material tracerMaterial;

    [Header("Ekspozycja")]
    [SerializeField] float range = 50f;
    [Tooltip("Bliżej niż tyle (m) licznik rośnie z pełnym tempem.")]
    [SerializeField] float nearDistance = 8f;
    [Tooltip("Tempo licznika na maksymalnym zasięgu (ułamek pełnego).")]
    [SerializeField, Range(0f, 1f)] float farRate = 0.25f;
    [Tooltip("Mnożnik tempa, gdy gracz nie jest na pociągu.")]
    [SerializeField] float offTrainRate = 0.55f;
    [Tooltip("Mnożnik tempa, gdy gracz stoi / jedzie na tym samym pociągu.")]
    [SerializeField] float onTrainRate = 1.4f;
    [Tooltip("O ile najwyżej ruch w bok spowalnia licznik.")]
    [SerializeField, Range(0f, 0.9f)] float maxWeaveSlowdown = 0.3f;
    [Tooltip("Prędkość w bok (m/s względem gangstera), przy której spowolnienie jest pełne.")]
    [SerializeField] float fullWeaveSpeed = 6f;
    [Tooltip("Ekspozycja (s), od której gangster strzela.")]
    [SerializeField] float fireThreshold = 1.5f;
    [SerializeField] float maxExposure = 4f;
    [Tooltip("Spadek ekspozycji (s na sekundę) bez linii strzału.")]
    [SerializeField] float exposureDecay = 0.8f;

    [Header("Poza dachem: kiedy w ogóle mogą trafić")]
    [Tooltip("Maksymalna odległość (m) od gangstera.")]
    [SerializeField] float besideDistance = 12f;
    [Tooltip("Maksymalna różnica prędkości (m/s) między rowerem a gangsterem uznawana za równą jazdę.")]
    [SerializeField] float besideSpeedDifference = 4f;
    [Tooltip("Tyle sekund trzeba jechać blisko i równo, zanim mogą trafić.")]
    [SerializeField] float besideSteadyTime = 1.5f;

    [Header("Ogień")]
    [SerializeField] float fireIntervalMin = 0.45f;
    [SerializeField] float fireIntervalMax = 0.8f;
    [Tooltip("Tyle pierwszych pocisków serii zawsze chybia.")]
    [SerializeField] int warningShots = 2;
    [SerializeField, Range(0f, 1f)] float hitChanceMin = 0.2f;
    [SerializeField, Range(0f, 1f)] float hitChanceMax = 0.7f;
    [Tooltip("Szansa trafienia na dachu (od progu do pełnej ekspozycji).")]
    [SerializeField, Range(0f, 1f)] float roofHitChanceMin = 0.45f;
    [SerializeField, Range(0f, 1f)] float roofHitChanceMax = 0.9f;
    [Tooltip("Mnożnik szansy trafienia w powietrzu, na ścianie i w dashu.")]
    [SerializeField, Range(0f, 1f)] float maneuverFactor = 0.4f;
    [SerializeField] float damage = 18f;
    [Tooltip("Minimalny odstęp (s) między trafieniami od wszystkich gangsterów razem.")]
    [SerializeField] float hitCooldown = 0.45f;
    [Tooltip("Jak mocno trafienie zakłóca celowanie Big Smoke'a (0..1).")]
    [SerializeField, Range(0f, 1f)] float turretShake = 0.8f;

    [Header("Efekty")]
    [SerializeField] float tracerLife = 0.1f;
    [SerializeField, Range(0f, 1f)] float volume = 0.6f;

    class Shooter
    {
        public float exposure, fireTimer, scanTimer, steady;
        public int shots;
        public bool sees;
        public Vector3 lastPos, velocity;
        public bool hasPos;
    }

    readonly Dictionary<Gangster, Shooter> shooters = new Dictionary<Gangster, Shooter>();
    readonly RaycastHit[] hits = new RaycastHit[24];
    Rigidbody bikeBody;
    LineRenderer[] tracers;
    float[] tracerTimers;
    int nextTracer;
    float lastHitTime = -99f;
    AudioSource audioSource;
    AudioClip shotClip, whizzClip;
    // diagnostyka (wypisywana do konsoli po wyjściu z Play mode)
    int statShots, statHits;
    float statSeenTime, statTrainTime, statMaxExposure;

    void Awake()
    {
        if (bike == null) bike = FindFirstObjectByType<BikeController>();
        if (health == null) health = FindFirstObjectByType<PlayerHealth>();
        if (turret == null) turret = FindFirstObjectByType<AutoTurret>();
        if (train == null) train = FindFirstObjectByType<TrainController>();
        if (bike != null) bikeBody = bike.GetComponent<Rigidbody>();

        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.spatialBlend = 0f;
        audioSource.playOnAwake = false;
        shotClip = ProcAudio.Gunshot(0.25f, 0.35f);
        whizzClip = ProcAudio.Tick(0.04f);

        tracers = new LineRenderer[12];
        tracerTimers = new float[tracers.Length];
        for (int i = 0; i < tracers.Length; i++)
        {
            var go = new GameObject("EnemyTracer" + i);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.useWorldSpace = true;
            lr.widthMultiplier = 0.05f;
            lr.sharedMaterial = tracerMaterial;
            lr.startColor = new Color(1f, 0.8f, 0.4f, 1f);
            lr.endColor = new Color(1f, 0.25f, 0.1f, 0.3f);
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.enabled = false;
            tracers[i] = lr;
        }
    }

    void Start() => Debug.Log($"[GangsterFire] aktywny: gangsterów {Gangster.All.Count}");

    void OnDestroy() => Debug.Log($"[GangsterFire] strzały {statShots}, trafienia {statHits}, na pociągu {statTrainTime:0.0} s, " +
                                  $"czas z linią strzału (suma po gangsterach) {statSeenTime:0.0} s, maks. ekspozycja {statMaxExposure:0.00} s");

    /// <summary>Stan początkowy (restart misji).</summary>
    public void ResetState()
    {
        shooters.Clear();
        lastHitTime = -99f;
        foreach (var t in tracers) t.enabled = false;
    }

    // Prędkość gangsterów liczymy sami z przemieszczeń: jadą na kinematycznych wagonach.
    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        foreach (var pair in shooters)
        {
            if (pair.Key == null) continue;
            var s = pair.Value;
            Vector3 p = pair.Key.transform.position;
            s.velocity = s.hasPos ? (p - s.lastPos) / dt : Vector3.zero;
            s.lastPos = p;
            s.hasPos = true;
        }
    }

    void Update()
    {
        float dt = Time.deltaTime;
        for (int i = 0; i < tracers.Length; i++)
            if (tracers[i].enabled && (tracerTimers[i] -= dt) <= 0f) tracers[i].enabled = false;

        if (bike == null || health == null || dt <= 0f) return;
        var mission = MissionManager.Instance;
        if (mission != null && (mission.CurrentPhase != MissionManager.Phase.Running || mission.Waiting)) return;

        // Po przewróceniu i tuż po wstaniu gangsterzy zaczynają od zera.
        if (!health.CanBeHit)
        {
            foreach (var s in shooters.Values) { s.exposure = 0f; s.steady = 0f; s.shots = 0; }
            return;
        }

        Vector3 target = bike.transform.position + Vector3.up * 1f;
        bool onRoof = train != null && train.IsAboveRoof(bike.transform.position);
        if (onRoof) statTrainTime += dt;
        bool maneuver = bike.Airborne || bike.OnWall || bike.Dashing;
        Vector3 bikeVelocity = bikeBody != null ? bikeBody.linearVelocity : Vector3.zero;

        foreach (var g in Gangster.All)
        {
            if (!shooters.TryGetValue(g, out var s)) shooters[g] = s = new Shooter();
            if (!g.Alive) { s.exposure = 0f; continue; }

            Vector3 from = g.AimPosition + Vector3.up * 0.3f;
            Vector3 to = target - from;
            float dist = to.magnitude;

            s.scanTimer -= dt;
            if (s.scanTimer <= 0f) { s.scanTimer = 0.1f; s.sees = dist <= range && HasLineOfSight(g, from, target); }

            bool steadyBeside = dist <= besideDistance && (bikeVelocity - s.velocity).magnitude <= besideSpeedDifference;
            s.steady = s.sees && steadyBeside ? s.steady + dt : 0f;

            if (!s.sees)
            {
                s.exposure = Mathf.Max(0f, s.exposure - exposureDecay * dt);
                if (s.exposure < fireThreshold) s.shots = 0;
                continue;
            }

            float rate = Mathf.Lerp(1f, farRate, Mathf.InverseLerp(nearDistance, range, dist));
            rate *= onRoof ? onTrainRate : offTrainRate;
            float lateral = Vector3.ProjectOnPlane(bikeVelocity - s.velocity, to / Mathf.Max(0.01f, dist)).magnitude;
            rate *= 1f - maxWeaveSlowdown * Mathf.Clamp01(lateral / fullWeaveSpeed);
            s.exposure = Mathf.Min(maxExposure, s.exposure + rate * dt);
            statSeenTime += dt;
            statMaxExposure = Mathf.Max(statMaxExposure, s.exposure);

            s.fireTimer -= dt;
            if (s.exposure < fireThreshold || s.fireTimer > 0f) continue;
            s.fireTimer = Random.Range(fireIntervalMin, fireIntervalMax);
            Shoot(s, from, target, onRoof, maneuver);
        }
    }

    void Shoot(Shooter s, Vector3 from, Vector3 target, bool onRoof, bool maneuver)
    {
        float t = Mathf.InverseLerp(fireThreshold, maxExposure, s.exposure);
        float chance = onRoof ? Mathf.Lerp(roofHitChanceMin, roofHitChanceMax, t) : Mathf.Lerp(hitChanceMin, hitChanceMax, t);
        if (!onRoof && s.steady < besideSteadyTime) chance = 0f;   // strzał na postrach
        if (maneuver) chance *= maneuverFactor;
        bool hit = s.shots >= warningShots && Time.time - lastHitTime >= hitCooldown && Random.value < chance;
        s.shots++;
        statShots++;

        Vector3 end = target;
        if (hit && health.Hit(damage, from))
        {
            lastHitTime = Time.time;
            statHits++;
            if (turret != null) turret.Shake(turretShake);
        }
        else
        {
            // Chybienie przelatuje obok i leci dalej – widać i słychać, że ktoś do nas strzela.
            Vector3 side = Vector3.Cross(Vector3.up, target - from).normalized * (Random.value < 0.5f ? -1f : 1f);
            end = target + side * Random.Range(0.8f, 2f) + Vector3.up * Random.Range(-0.5f, 0.8f);
            end += (end - from).normalized * 6f;
            Play(whizzClip, 0.7f, 1f);
        }

        var lr = tracers[nextTracer];
        tracerTimers[nextTracer] = tracerLife;
        nextTracer = (nextTracer + 1) % tracers.Length;
        lr.SetPosition(0, from);
        lr.SetPosition(1, end);
        lr.enabled = true;
        Play(shotClip, Mathf.Lerp(1f, 0.35f, Vector3.Distance(from, target) / range), 0.85f);
    }

    /// <summary>Linia strzału od gangstera do rowerzysty; wagony (także własny) są osłoną, inni gangsterzy nie.</summary>
    bool HasLineOfSight(Gangster g, Vector3 from, Vector3 to)
    {
        Vector3 dir = to - from;
        float dist = dir.magnitude;
        if (dist < 0.01f) return true;
        int n = Physics.RaycastNonAlloc(from, dir / dist, hits, dist, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var col = hits[i].collider;
            if (col.transform.IsChildOf(bike.transform) || col.GetComponentInParent<Gangster>() != null) continue;
            return false;
        }
        return n < hits.Length;
    }

    void Play(AudioClip clip, float gain, float pitch)
    {
        if (clip == null) return;
        audioSource.pitch = pitch * Random.Range(0.92f, 1.08f);
        audioSource.PlayOneShot(clip, volume * gain * GameSettings.EffectsGain);
    }
}
