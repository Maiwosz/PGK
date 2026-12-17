using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pociąg jadący po TrackPath: lokomotywa i wagony ustawiane są na ścieżce parami wózków, więc na łukach
/// i wzniesieniach wagony poprawnie się wychylają. Rozpędza się do zadanej prędkości maksymalnej (km/h).
/// Wagony mają kinematyczne kolizje – rower, który w nie wjedzie, ulega wypadkowi.
/// </summary>
public class TrainController : MonoBehaviour
{
    [SerializeField] TrackPath path;
    [SerializeField] GameObject locomotivePrefab;
    [SerializeField] GameObject wagonPrefab;
    [SerializeField] Material[] wagonBodyMaterials;
    [SerializeField] int wagonCount = 6;

    [Header("Ładunek")]
    [Tooltip("Doczepiany do pierwszego wagonu za lokomotywą (gangsterzy na dachu).")]
    [SerializeField] GameObject cargoPrefab;

    [Header("Wymiary")]
    [SerializeField] float carLength = 18f;
    [SerializeField] float gap = 1.2f;
    [Tooltip("Odległość między wózkami wagonu (m) – określa, jak wagon układa się na łuku.")]
    [SerializeField] float bogieSpacing = 11f;
    [Tooltip("Wysokość pivotu wagonu nad osią toru (szyny wystają ok. 0,3 m ponad podsypkę).")]
    [SerializeField] float railHeight = 0.3f;

    [Header("Ruch")]
    [Tooltip("Prędkość pociągu (km/h), gdy gracz jest blisko wagonu z gangsterami.")]
    [SerializeField, Min(0f)] float maxSpeedKmh = 30f;
    [SerializeField] float acceleration = 1f;
    [Tooltip("Po ilu sekundach od startu pociąg rusza.")]
    [SerializeField] float startDelay = 5f;
    [Tooltip("Zapas (m) między końcem składu a początkiem trasy przy starcie.")]
    [SerializeField] float startMargin = 8f;

    [Header("Prędkość zależna od odległości gracza od wagonu z gangsterami")]
    [Tooltip("Najniższa prędkość (km/h), gdy gracz został daleko z tyłu.")]
    [SerializeField, Min(0f)] float minSpeedKmh = 15f;
    [Tooltip("Najwyższa prędkość (km/h), gdy gracz wyprzedził daleko wagon.")]
    [SerializeField, Min(0f)] float aheadSpeedKmh = 45f;
    [Tooltip("Z tyłu: od tej odległości (m) pociąg zaczyna zwalniać...")]
    [SerializeField] float behindSlowStart = 15f;
    [Tooltip("...a od tej jedzie z prędkością minimalną.")]
    [SerializeField] float behindSlowFull = 80f;
    [Tooltip("Z przodu: od tej odległości (m) pociąg zaczyna przyspieszać...")]
    [SerializeField] float aheadFastStart = 10f;
    [Tooltip("...a od tej jedzie z prędkością najwyższą.")]
    [SerializeField] float aheadFastFull = 50f;

    [Header("Strefa dachu (wykrywanie, że gracz jest z gangsterami na górze)")]
    [Tooltip("Połowa szerokości strefy (m) od osi wagonu – tyle co dach, żeby jazda obok i po bocznej ścianie się nie liczyła.")]
    [SerializeField] float roofHalfWidth = 1.6f;
    [Tooltip("Dół strefy (m) nad pivotem wagonu – tuż pod powierzchnią dachu.")]
    [SerializeField] float roofBottom = 4.4f;
    [Tooltip("Góra strefy (m) nad pivotem wagonu – wysoki skok nad dachem nadal się liczy.")]
    [SerializeField] float roofTop = 11f;

    readonly List<Transform> cars = new List<Transform>();
    readonly List<Rigidbody> bodies = new List<Rigidbody>();
    // pozy wagonów z poprzedniego i bieżącego kroku fizyki – z nich liczymy prędkość punktów na wagonie
    readonly List<Pose> prevPoses = new List<Pose>();
    readonly List<Pose> poses = new List<Pose>();
    float frontDistance;
    float speed;
    float elapsed;

    /// <summary>Wagon z ładunkiem (pierwszy za lokomotywą) – albo null.</summary>
    public Transform CargoCar { get; private set; }
    /// <summary>Gdy true, pociąg hamuje i staje (np. po wygranej misji).</summary>
    public bool Halted { get; set; }
    /// <summary>Gdy true, pociąg stoi, a odliczanie do ruszenia nie biegnie (misja czeka, aż gracz zacznie pedałować).</summary>
    public bool Waiting { get; set; }
    /// <summary>Ile sekund zostało do ruszenia pociągu.</summary>
    public float TimeToStart => Mathf.Max(0f, startDelay - elapsed);
    public float Speed => speed;
    public float SpeedKmh => speed * 3.6f;
    /// <summary>Pozycja ścigającego gracza (ustawia misja); null = pociąg jedzie ze stałą prędkością.</summary>
    public Vector3? Chaser { get; set; }
    public float TargetSpeed => TargetSpeedKmh() / 3.6f;
    public float TrainLength => (wagonCount + 1) * carLength + wagonCount * gap;
    /// <summary>Dystans czoła pociągu od początku ścieżki (m).</summary>
    public float FrontDistance => frontDistance;
    public float RemainingDistance => path != null ? Mathf.Max(0f, path.Length - frontDistance) : 0f;
    public float MaxSpeedKmh { get => maxSpeedKmh; set => maxSpeedKmh = Mathf.Max(0f, value); }

    void Start()
    {
        if (path == null && MissionMap.Instance != null) path = MissionMap.Instance.Track;
        if (path == null || locomotivePrefab == null || wagonPrefab == null) { enabled = false; return; }

        frontDistance = TrainLength + startMargin;
        for (int i = 0; i <= wagonCount; i++)
        {
            var go = Instantiate(i == 0 ? locomotivePrefab : wagonPrefab, transform);
            go.name = i == 0 ? "Locomotive" : "Wagon" + i;
            if (i > 0 && wagonBodyMaterials != null && wagonBodyMaterials.Length > 0)
            {
                var body = go.transform.Find("Body");
                if (body != null) body.GetComponent<Renderer>().sharedMaterial = wagonBodyMaterials[(i - 1) % wagonBodyMaterials.Length];
            }
            cars.Add(go.transform);
            bodies.Add(go.GetComponent<Rigidbody>());
            prevPoses.Add(new Pose(go.transform.position, go.transform.rotation));
            poses.Add(prevPoses[prevPoses.Count - 1]);
            if (i == 1 && cargoPrefab != null)
            {
                var cargo = Instantiate(cargoPrefab, go.transform);
                cargo.name = "Cargo";
                cargo.transform.localPosition = Vector3.zero;
                cargo.transform.localRotation = Quaternion.identity;
                CargoCar = go.transform;
            }
        }
        Place(false);
    }

    /// <summary>
    /// Zadana prędkość: gracz z tyłu – pociąg zwalnia (łatwiej nadgonić), a w miarę zbliżania się przyspiesza;
    /// gracz z przodu – pociąg przyspiesza. Odległość liczona od wagonu z gangsterami, ze znakiem wzdłuż toru.
    /// </summary>
    float TargetSpeedKmh()
    {
        if (!Chaser.HasValue || CargoCar == null) return maxSpeedKmh;
        Vector3 to = Chaser.Value - CargoCar.position;
        to.y = 0f;
        float distance = to.magnitude;
        if (Vector3.Dot(to, CargoCar.forward) < 0f)
            return Mathf.Lerp(maxSpeedKmh, minSpeedKmh, Mathf.InverseLerp(behindSlowStart, behindSlowFull, distance));
        return Mathf.Lerp(maxSpeedKmh, aheadSpeedKmh, Mathf.InverseLerp(aheadFastStart, aheadFastFull, distance));
    }

    void FixedUpdate()
    {
        if (Waiting) { Place(true); return; }     // stoi na miejscu (ustawiony na torze), czas do ruszenia nie biegnie
        float dt = Time.fixedDeltaTime;
        elapsed += dt;
        if (elapsed >= startDelay)
            speed = Halted ? Mathf.MoveTowards(speed, 0f, 2.5f * dt) : Mathf.MoveTowards(speed, TargetSpeed, acceleration * dt);

        float max = path.Length;
        frontDistance = Mathf.Min(frontDistance + speed * dt, max);
        if (frontDistance >= max) speed = 0f;      // koniec trasy (za Frederick Bridge) – pociąg staje
        Place(true);
    }

    void Place(bool physics)
    {
        for (int i = 0; i < cars.Count; i++)
        {
            float center = frontDistance - carLength * 0.5f - i * (carLength + gap);
            path.SampleAtDistance(center + bogieSpacing * 0.5f, out Vector3 front, out _);
            path.SampleAtDistance(center - bogieSpacing * 0.5f, out Vector3 rear, out _);
            Vector3 d = front - rear;
            if (d.sqrMagnitude < 1e-4f) continue;
            Vector3 pos = (front + rear) * 0.5f + Vector3.up * railHeight;
            Quaternion rot = Quaternion.LookRotation(d.normalized, Vector3.up);
            var pose = new Pose(pos, rot);
            prevPoses[i] = physics ? poses[i] : pose;   // ustawienie bez fizyki (restart) to teleport, nie ruch
            poses[i] = pose;
            if (physics && bodies[i] != null) { bodies[i].MovePosition(pos); bodies[i].MoveRotation(rot); }
            else cars[i].SetPositionAndRotation(pos, rot);
        }
    }

    /// <summary>Ustawia pociąg na starcie trasy (restart misji).</summary>
    public void ResetTrain()
    {
        frontDistance = TrainLength + startMargin;
        speed = 0f;
        elapsed = 0f;
        Halted = false;
        Chaser = null;
        if (cars.Count > 0) Place(false);
    }

    /// <summary>
    /// Ruch punktu na wagonie: pozioma prędkość (m/s) i prędkość obrotu wagonu (stopnie/s). False, gdy ciało nie jest wagonem.
    /// </summary>
    public bool TryGetPointMotion(Rigidbody body, Vector3 point, out Vector3 velocity, out float yawRate, out Transform car)
    {
        velocity = Vector3.zero;
        yawRate = 0f;
        car = null;
        int i = body != null ? bodies.IndexOf(body) : -1;
        if (i < 0) return false;
        Pose from = prevPoses[i], to = poses[i];
        Vector3 local = Quaternion.Inverse(from.rotation) * (point - from.position);
        velocity = (to.position + to.rotation * local - point) / Time.fixedDeltaTime;
        velocity.y = 0f;
        yawRate = Mathf.DeltaAngle(from.rotation.eulerAngles.y, to.rotation.eulerAngles.y) / Time.fixedDeltaTime;
        car = cars[i];
        return true;
    }

    /// <summary>Czy punkt jest na dachu pociągu albo nad nim (strefy sąsiednich wagonów stykają się, więc przerwy też się liczą).</summary>
    public bool IsAboveRoof(Vector3 point)
    {
        foreach (var c in cars)
        {
            Vector3 p = c.InverseTransformPoint(point);
            if (Mathf.Abs(p.x) <= roofHalfWidth && Mathf.Abs(p.z) <= (carLength + gap) * 0.5f && p.y >= roofBottom && p.y <= roofTop) return true;
        }
        return false;
    }

    void OnDrawGizmos()
    {
        Gizmos.color = new Color(1f, 0.3f, 0.2f, 0.8f);
        foreach (var c in cars)
        {
            Gizmos.matrix = c.localToWorldMatrix;
            Gizmos.DrawWireCube(new Vector3(0f, (roofBottom + roofTop) * 0.5f, 0f), new Vector3(roofHalfWidth * 2f, roofTop - roofBottom, carLength + gap));
        }
        Gizmos.matrix = Matrix4x4.identity;
    }

    /// <summary>Najmniejsza odległość (m) od punktu do środka któregokolwiek wagonu.</summary>
    public float DistanceTo(Vector3 point)
    {
        float best = float.MaxValue;
        foreach (var c in cars) best = Mathf.Min(best, Vector3.Distance(point, c.position));
        return best == float.MaxValue ? 0f : best;
    }
}
