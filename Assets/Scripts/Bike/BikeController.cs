using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Prosta dynamika roweru: prędkość pochodzi z pedałowania (PedalDrive) minus opory,
/// a skręt z kąta kierownicy (HandlebarSteering) wg modelu rowerowego (yaw = v / L * tan(delta)).
/// Przechył (lean) jest tylko wizualny i wynika z przyspieszenia dośrodkowego.
/// Rower może się przewrócić (uderzenie w przeszkodę, poślizg w zakręcie / przy hamowaniu w zakręcie,
/// przewrócenie przez kierownicę przy mocnym hamowaniu przednim z dużej prędkości); wstaje się Spacją.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class BikeController : MonoBehaviour
{
    public enum FallKind { None, Collision, Slip }

    [Header("Referencje")]
    [SerializeField] PedalDrive pedals;
    [SerializeField] HandlebarSteering steering;
    [SerializeField] Transform leanPivot;
    [SerializeField] Transform[] spinningWheels;

    [Header("Geometria")]
    [SerializeField] float wheelbase = 1.12f;
    [SerializeField] float wheelRadius = 0.34f;

    [Header("Opory i hamulec")]
    [SerializeField] float rollingResistance = 0.08f;   // m/s^2
    [SerializeField] float airDrag = 0.0035f;           // m/s^2 na (m/s)^2
    [SerializeField] float maxSpeed = 25f;

    [Header("Hamulec (Lewy Alt)")]
    [Tooltip("Hamowanie przy wciśniętym hamulcu (m/s^2). Dawniej przód 6,5 + tył 3,5 po jednym na uchwyt.")]
    [SerializeField] float brakeDeceleration = 8f;

    [Header("Skok (Spacja)")]
    [Tooltip("Prędkość pionowa przy skoku (m/s).")]
    [SerializeField] float jumpSpeed = 4.5f;
    [Tooltip("Minimalny odstęp (s) między kolejnymi skokami.")]
    [SerializeField] float jumpCooldown = 0.2f;
    [Tooltip("Czas (s) po zjechaniu z krawędzi, w którym nadal można się wybić (coyote time).")]
    [SerializeField] float coyoteTime = 0.14f;
    [Tooltip("Liczba dodatkowych skoków w powietrzu (0 = pojedynczy skok, 1 = podwójny skok).")]
    [SerializeField] int maxAirJumps = 1;
    [Tooltip("Prędkość obrotu roweru w locie (stopnie/s) przy pełnym skręcie kierownicy.")]
    [SerializeField] float airYawSpeed = 110f;

    [Header("Parkour (wall-bounce i lądowanie)")]
    [Tooltip("Maksymalna prędkość pionowa (m/s) przy odbiciu od ściany pod płytkim kątem.")]
    [SerializeField] float wallBounceUpSpeed = 5.2f;
    [Tooltip("Maksymalny dodatkowy impuls prędkości (m/s) przy odbiciu pod płytkim kątem.")]
    [SerializeField] float wallBounceSpeedBoost = 2.5f;
    [Tooltip("Maksymalny kąt natarcia na ścianę (stopnie), przy którym działa wall-jump; powyżej = normalne zderzenie.")]
    [SerializeField, Range(10f, 80f)] float wallBounceMaxAngle = 55f;
    [Tooltip("Okno czasowe (s) po kontakcie ze ścianą w locie, w którym Spacja wykonuje wall-bounce.")]
    [SerializeField] float wallBounceWindow = 0.16f;
    [Tooltip("Ile sekund (s) trzeba NIE dotykać ściany po wall-jumpie, żeby móc go użyć ponownie w powietrzu.")]
    [SerializeField] float wallDetachResetTime = 0.25f;
    [Tooltip("Boost prędkości (m/s) za czyste lądowanie na zjeździe.")]
    [SerializeField] float downhillLandBoost = 2.5f;

    [Header("Game feel (kamera i skok)")]
    [Tooltip("Maksymalne rozszerzenie pola widzenia (FOV, stopnie) przy dużej prędkości.")]
    [SerializeField] float speedFovBoost = 10f;
    [Tooltip("Prędkość (m/s), przy której FOV osiąga maksimum.")]
    [SerializeField] float fovMaxSpeed = 20f;
    [Tooltip("Uniesienie przodu roweru (stopnie, ujemne = w górę) przy wybiciu.")]
    [SerializeField] float jumpPitchKick = -10f;
    [Tooltip("Maksymalne ugięcie kamery (m) przy twardym lądowaniu.")]
    [SerializeField] float landDipAmount = 0.08f;

    [Header("Cofanie (S)")]
    [Tooltip("Cofanie włącza się tylko na postoju / przy prawie zerowej prędkości (np. po wjechaniu w przeszkodę).")]
    [SerializeField] float reverseEngageSpeed = 0.3f;      // m/s
    [SerializeField] float reverseAcceleration = 1.2f;     // m/s^2
    [SerializeField] float maxReverseSpeed = 1.6f;         // m/s (~5,8 km/h)
    [Tooltip("Wytracanie ruchu wstecz po puszczeniu S.")]
    [SerializeField] float reverseDrag = 2.5f;             // m/s^2

    [Header("Teren")]
    [Tooltip("Jak mocno podjazd hamuje rower: 1 = prawdziwa grawitacja. Mniejsza wartość pozwala zachować pęd pod górę.")]
    [SerializeField, Range(0f, 1.5f)] float uphillInfluence = 0.14f;
    [Tooltip("Jak mocno zjazd napędza rower: 1 = prawdziwa grawitacja.")]
    [SerializeField, Range(0f, 1.5f)] float downhillInfluence = 0.5f;
    [Tooltip("Powyżej tej prędkości (m/s) wyjazd z rampy/stopnia zachowuje prędkość pionową (wybicie w powietrze).")]
    [SerializeField] float rampLaunchSpeed = 6f;
    [Tooltip("Ile (m/s^2) stoku potrafi utrzymać stojący rowerzysta nogami; bardziej stromy stok zaczyna zsuwać rower w tył. Hamulec dodaje swoje.")]
    [SerializeField] float standstillHold = 1.2f;
    [Tooltip("Jak daleko przed rowerem (m) sprawdzamy teren, by wjechać na próg zgodnie z jego nachyleniem.")]
    [SerializeField] float lookAhead = 1.1f;
    [Tooltip("Jak daleko za rowerem (m) – razem z lookAhead wyznacza bazę, z której liczone jest nachylenie dla grawitacji.")]
    [SerializeField] float lookBehind = 0.9f;
    [Tooltip("Maksymalna prędkość zjazdu tyłem ze stoku (m/s).")]
    [SerializeField] float maxRollBackSpeed = 8f;

    [Header("Skręt")]
    [Tooltip("Jaka część obrotu kierownicy przechodzi na koło (reszta to 'luz' geometrii).")]
    [SerializeField] float steerRatio = 0.5f;
    [Tooltip("Im większe, tym słabszy skręt przy dużej prędkości.")]
    [SerializeField] float speedSteerDamping = 0.06f;
    [Tooltip("Limit przyspieszenia bocznego (m/s^2) – powyżej rower 'nie dowiezie' zakrętu.")]
    [SerializeField] float maxLateralAccel = 7f;

    [Header("Przechył")]
    [SerializeField] float maxLean = 35f;
    [SerializeField] float leanSharpness = 6f;

    [Header("Upadki – uderzenie")]
    [Tooltip("Ile prędkości (m/s) rower traci w jednym kroku fizyki przy zderzeniu, żeby gracz się przewrócił (5,5 m/s ≈ 20 km/h).")]
    [SerializeField] float crashSpeedLoss = 5.5f;

    [Header("Poślizg / drift (bez upadku)")]
    [Tooltip("Łączne obciążenie przyczepności (m/s^2): zakręt i hamowanie dzielą jedną przyczepność. Powyżej – wejście w ślizg.")]
    [SerializeField] float slipLimit = 9f;
    [Tooltip("Jak długo (s) trzeba być ponad limitem, żeby wejść w ślizg (szybciej przy większym przeciążeniu).")]
    [SerializeField] float slipTime = 0.45f;
    [SerializeField] float slipRecoverTime = 0.35f;
    [Tooltip("Poniżej tej prędkości (m/s) nie ma poślizgu.")]
    [SerializeField] float minSlipSpeed = 2f;
    [Tooltip("Dodatkowe wytracanie prędkości (m/s^2) podczas ślizgu.")]
    [SerializeField] float slideDrag = 2.2f;
    [Tooltip("Dodatkowy przechył wizualny (stopnie) podczas ślizgu.")]
    [SerializeField] float slideExtraLean = 14f;

    [Header("Upadki – skutki i wstawanie")]
    [Tooltip("Hamowanie o podłoże (m/s^2), gdy rower leży.")]
    [SerializeField] float slideDeceleration = 4f;
    [Tooltip("Ile staminy (0..1) kosztuje upadek.")]
    [SerializeField] float fallStaminaLoss = 0.15f;
    [Tooltip("Tyle sekund trzeba poleżeć, zanim da się zacząć wstawać.")]
    [SerializeField] float minDownTime = 0.4f;
    [Tooltip("Ile sekund trzymać Spację, żeby wstać.")]
    [SerializeField] float standUpTime = 0.65f;
    [SerializeField] float fallRoll = 75f;    // docelowy przechył leżącego roweru (stopnie)
    [Tooltip("Czas (s) przewracania na bok przy poślizgu. Ruch przyspiesza jak swobodny spadek, od aktualnego przechyłu.")]
    [SerializeField] float fallDuration = 0.55f;
    [Header("Upadki – stanie na przednim kole (uderzenie / przewrócenie przez kierownicę)")]
    [Tooltip("Pochylenie roweru do przodu (stopnie) przy najsilniejszym uderzeniu; rower obraca się wokół przedniej opony.")]
    [SerializeField] float frontStandPitch = 42f;
    [Tooltip("Pochylenie przy najsłabszym uderzeniu, które jeszcze przewraca.")]
    [SerializeField] float frontStandMinPitch = 22f;
    [Tooltip("Czas (s) unoszenia tyłu roweru (zwalnia pod koniec jak rzut w górę).")]
    [SerializeField] float frontStandTime = 0.3f;
    [Tooltip("Czas (s) przewracania się na bok po staniu na przednim kole (przyspiesza jak spadek).")]
    [SerializeField] float toppleTime = 0.55f;
    [Tooltip("Pozycja przedniej opony przy podłożu (z), wokół niej obraca się rower.")]
    [SerializeField] float frontContactZ = 0.57f;
    [Tooltip("Prędkość uderzenia (m/s), przy której pochylenie jest maksymalne.")]
    [SerializeField] float fullSeverityImpactSpeed = 10f;
    [Tooltip("Promień (m) kamery przy sprawdzaniu kolizji z przeszkodami podczas upadku.")]
    [SerializeField] float cameraRadius = 0.15f;

    Rigidbody rb;
    float speed;
    float yaw;
    float yawRate;              // rad/s, + = w prawo
    float lean;                 // stopnie, + = w prawo
    Vector3 lastForward;
    Vector3 groundTangent = Vector3.forward;
    Vector3 groundNormal = Vector3.up;
    float slopeAccel;
    float slopePitch;
    bool grounded;
    Vector3 startPosition;

    // Awaryjny powrót: gdyby rower mimo wszystko wypadł poza kolizję mapy (dziura w siatce), wraca na ostatnie pewne miejsce.
    [Header("Zabezpieczenie przed wypadnięciem z mapy")]
    [Tooltip("Spadek (m) poniżej ostatniego pewnego miejsca, po którym rower wraca na to miejsce.")]
    [SerializeField] float fallOutDepth = 6f;
    [Header("Wjazd na niskie stopnie")]
    [Tooltip("Gdy podłoże pod którymś kołem jest wyżej od roweru o więcej niż tyle (m), rower zaczyna wjeżdżać na stopień.")]
    [SerializeField] float stepClimbMinGap = 0.012f;
    [Tooltip("O ile bardziej w górę (sinus nachylenia) niż stok pod rowerem musi iść prędkość, by uznać wjazd na skos.")]
    [SerializeField] float stepClimbPitchMargin = 0.08f;
    [Tooltip("Wspinanie kończy się, gdy rower jest wyżej niż tyle (m) ponad podłożem pod osiami kół.")]
    [SerializeField] float stepClimbTopMargin = 0.1f;
    [Tooltip("Ile sinusa nachylenia toru ruchu na każdy metr brakującej wysokości (większe = bardziej stromy wjazd).")]
    [SerializeField] float stepClimbGain = 8f;
    bool climbing;
    bool wasClimbing;
    float climbPitchSin;

    [Header("Opadanie po podskoku")]
    [Tooltip("Wysokość środka roweru nad podłożem (m) w spoczynku – punkt odniesienia dla wykrywania „zawisu”.")]
    [SerializeField] float groundClearance = 0.02f;
    [Tooltip("Gdy rower jest wyżej niż to nad podłożem, spada grawitacją (po podskoku na krawędzi) zamiast dociskać się wolno do ziemi.")]
    [SerializeField] float hoverEnterHeight = 0.06f;
    [SerializeField] float hoverExitHeight = 0.02f;
    [SerializeField] float tireRadius = 0.3575f;
    [SerializeField] float wheelAxleFront = 0.57f;
    [SerializeField] float wheelAxleRear = 0.55f;
    [Tooltip("O ile (m) środek roweru może przekroczyć wysokość podłoża przed nim podczas wspinania się na stopień.")]
    [SerializeField] float climbCeilingMargin = 0.04f;
    float groundGap;
    float climbCeilingY;
    bool hovering;
    Vector3 safePosition;
    float safeYaw;
    float groundedTime;
    bool hasSafe;
    float startYaw;
    bool reverseHeld;
    bool controlLocked;
    float jumpBufferTimer;
    float jumpCooldownTimer;
    float jumpAirTimer;
    float coyoteTimer;
    int airJumpsLeft;
    bool airborne;
    float pendingJumpVelY;
    float wallContactTimer;
    float wallBounceCooldownTimer;
    bool wallJumpReady = true;
    float wallDetachTimer;
    Vector3 wallNormal;
    float wallApproachAngle;
    float preWallSpeed;
    float lastAirVelY;
    float jumpPitch;
    float landDip;
    Camera viewCamera;
    float baseFov;
    [SerializeField, Tooltip("Hamowanie (m/s^2) roweru, gdy gracz traci kontrolę po końcu misji.")] float lockedBrakeDeceleration = 5f;

    // upadki
    bool fallen;
    FallKind fallKind;
    float fallSide = 1f;        // + = w prawo
    float fallAmount;           // 0..1 – ogólny stopień wizualnego przewrócenia (dla kamery)
    float pitchAmt;             // 0..1 – udział maksymalnego pochylenia do przodu
    float rollAmt;              // 0..1 – udział przewrócenia na bok
    float fallClock;            // s od początku upadku
    float fallSeverity;         // 0..1 – siła uderzenia (skaluje pochylenie)
    float standSmooth;          // wygładzony postęp wstawania
    float downTimer;
    float standProgress;
    float slip;
    float gripLoad;
    bool sliding;
    float slideSide = 1f;
    string fallText = "";

    // kamera (dziecko leanPivot) – podczas upadku nie może wchodzić w przeszkody
    Transform cameraTf;
    Vector3 cameraBaseLocalPos;
    Vector3 cameraRestLocalToRoot;
    readonly RaycastHit[] camHits = new RaycastHit[8];
    readonly RaycastHit[] groundHits = new RaycastHit[16];

    /// <summary>Prędkość do przodu (m/s) – przy cofaniu 0.</summary>
    public float Speed => Mathf.Max(0f, speed);
    /// <summary>Prędkość ze znakiem (km/h) – ujemna przy cofaniu.</summary>
    public float SpeedKmh => speed * 3.6f;
    public bool Reversing => speed < -0.05f;
    /// <summary>Prędkość kątowa skrętu (rad/s, + = w prawo).</summary>
    public float YawRate => yawRate;
    public float Lean => lean;
    public bool Braking { get; private set; }
    public bool Airborne => airborne;
    public int AirJumpsLeft => airJumpsLeft;

    /// <summary>Gdy true, gracz nie steruje (koniec misji): rower hamuje i staje, wejście z klawiatury jest ignorowane.</summary>
    public bool ControlLocked
    {
        get => controlLocked;
        set
        {
            controlLocked = value;
            if (value) { Braking = reverseHeld = false; jumpBufferTimer = 0f; }
            if (pedals != null) pedals.enabled = !value && !fallen;
            if (steering != null) { if (value) steering.ResetSteering(); steering.enabled = !value && !fallen; }
        }
    }
    /// <summary>Ile razy rowerzysta się przewrócił od startu.</summary>
    public int FallCount { get; private set; }

    public bool Fallen => fallen;
    public FallKind LastFallKind => fallKind;
    /// <summary>Opis ostatniego upadku (do HUD).</summary>
    public string FallText => fallText;
    /// <summary>Postęp wstawania 0..1.</summary>
    public float StandProgress => standProgress;
    /// <summary>Można już zacząć wstawać (poleżało się dość długo i rower prawie stoi).</summary>
    public bool CanStandUp => fallen && downTimer >= minDownTime && Mathf.Abs(speed) < 0.5f;
    /// <summary>Obciążenie przyczepności: 1 = granica poślizgu.</summary>
    public float GripLoad => gripLoad;
    /// <summary>Jak blisko upadku jesteśmy (0..1): max z poślizgu i przewrócenia przez przedni hamulec.</summary>
    public float FallRisk => Mathf.Clamp01(slip);
    public bool Sliding => sliding;
    public string RiskLabel => sliding ? "ŚLIZG" : "POŚLIZG";

    /// <summary>Zdarzenia roweru dla telemetrii ("fall Slip ...", "stand_up ...").</summary>
    public event System.Action<string> Logged;
    /// <summary>Wciśnięto R. Jeśli ktoś nasłuchuje (np. MissionManager), on odpowiada za restart; inaczej rower resetuje się sam.</summary>
    public event System.Action RestartRequested;

    /// <summary>Gracz zaczął pedałować od ostatniego resetu roweru (pierwszy skok pedału). Misja czeka na to, zanim ruszy.</summary>
    public bool HasPedaled { get; private set; }

    void OnPedalJudged(PedalDrive.Foot foot, PedalDrive.Judgement judgement, float error, float multiplier)
    {
        if (judgement == PedalDrive.Judgement.Start) HasPedaled = true;
    }

    void OnDestroy()
    {
        if (pedals != null) pedals.Judged -= OnPedalJudged;
    }

    void Awake()
    {
        if (pedals != null) pedals.Judged += OnPedalJudged;
        rb = GetComponent<Rigidbody>();
        startPosition = transform.position;
        startYaw = transform.eulerAngles.y;
        yaw = startYaw;
        lastForward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;

        var cam = GetComponentInChildren<Camera>();
        if (cam != null)
        {
            viewCamera = cam;
            baseFov = cam.fieldOfView;
            cameraTf = cam.transform;
            cameraBaseLocalPos = cameraTf.localPosition;
            cameraRestLocalToRoot = transform.InverseTransformPoint(cameraTf.position);
        }
    }

    /// <summary>Zapamiętuje miejsce, w którym rower stabilnie stał na ziemi, i przywraca je po wypadnięciu poza mapę.</summary>
    void TrackSafePosition(float dt)
    {
        if (grounded && groundNormal.y > 0.7f)
        {
            groundedTime += dt;
            if (groundedTime > 0.75f) { safePosition = rb.position; safeYaw = yaw; hasSafe = true; }
        }
        else groundedTime = 0f;

        if (hasSafe && rb.position.y < safePosition.y - fallOutDepth)
        {
            rb.position = safePosition + Vector3.up * 0.1f;
            rb.rotation = Quaternion.Euler(0f, safeYaw, 0f);
            rb.linearVelocity = Vector3.zero;
            yaw = safeYaw;
            speed = 0f;
            lastForward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            groundedTime = 0f;
            Logged?.Invoke("fall_out_recover");
        }
    }

    /// <summary>Promień w dół, który pomija collidery samego roweru (inaczej tylne koło/rama dają fałszywe nachylenie).</summary>
    bool GroundRay(Vector3 origin, float maxDistance, out RaycastHit best)
    {
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, groundHits, maxDistance, ~0, QueryTriggerInteraction.Ignore);
        best = default;
        float nearest = float.MaxValue;
        bool found = false;
        for (int i = 0; i < n; i++)
        {
            var h = groundHits[i];
            if (h.collider.attachedRigidbody == rb || h.collider.transform.IsChildOf(transform)) continue;
            if (h.distance < nearest) { nearest = h.distance; best = h; found = true; }
        }
        return found;
    }

    /// <summary>Wyznacza nachylenie podłoża pod rowerem: kierunek jazdy wzdłuż stoku i przyspieszenie od grawitacji.</summary>
    void SampleGround()
    {
        Vector3 flat = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        slopeAccel = 0f;
        groundTangent = flat;
        groundGap = 0f;
        climbCeilingY = float.PositiveInfinity;
        float frontGroundY = float.NegativeInfinity;
        if (GroundRay(rb.position + Vector3.up * 0.5f, 1.2f, out RaycastHit hit))
        {
            Vector3 t = Vector3.ProjectOnPlane(flat, hit.normal);
            if (t.sqrMagnitude > 1e-4f)
            {
                t.Normalize();
                Vector3 accelDir = t;

                // Teren z siatki 2 m ma ostre „fasetki” (krótka górka = nagły próg 15–20°). Dwa dodatkowe promienie:
                //  - przed rowerem: jeśli tam teren wznosi się szybciej niż pod środkiem, kierujemy prędkość już
                //    wzdłuż tego wzniesienia, żeby przednie koło nie uderzało w próg i nie traciło prędkości,
                //  - z tyłu: nachylenie dla grawitacji liczymy ze „średniej” między tyłem a przodem (ok. 2 m),
                //    więc krótki próg nie hamuje roweru jak ściana.
                bool hasFront = GroundRay(rb.position + flat * lookAhead + Vector3.up * 0.5f, 1.2f + lookAhead * 0.7f, out RaycastHit front);
                bool hasRear = GroundRay(rb.position - flat * lookBehind + Vector3.up * 0.5f, 1.2f + lookBehind * 0.7f, out RaycastHit rear);
                if (hasFront)
                {
                    frontGroundY = front.point.y;
                    Vector3 ahead = (front.point - hit.point);
                    if (ahead.sqrMagnitude > 0.04f)
                    {
                        ahead.Normalize();
                        if (ahead.y > t.y) t = ahead;
                    }
                    if (hasRear)
                    {
                        Vector3 span = front.point - rear.point;
                        if (span.sqrMagnitude > 0.25f) accelDir = span.normalized;
                    }
                }
                groundTangent = t;
                float rawSlope = Vector3.Dot(Physics.gravity, accelDir);   // < 0 pod górę, > 0 z góry
                slopeAccel = rawSlope * (rawSlope < 0f ? uphillInfluence : downhillInfluence);
            }
            // Odniesienie wysokości: najwyższy z punktów pod środkiem i obiema osiami kół (jedno koło może stać na
            // krawężniku, a rower nie przechyla się), żeby docisk nie wpychał koła w stopień.
            float refY = hit.point.y;
            if (GroundRay(rb.position + flat * wheelAxleFront + Vector3.up * 0.5f, 1.2f, out RaycastHit fw)) refY = Mathf.Max(refY, fw.point.y);
            if (GroundRay(rb.position - flat * wheelAxleRear + Vector3.up * 0.5f, 1.2f, out RaycastHit rw)) refY = Mathf.Max(refY, rw.point.y);
            // Na stoku środek koła leży wyżej niż na płaskim (r/cos − r) – to nie jest zawis.
            groundGap = rb.position.y - refY - groundClearance - tireRadius * (1f / Mathf.Max(0.5f, hit.normal.y) - 1f);
            // Wspinanie nie powinno unieść roweru wyżej niż podłoże widziane przed nim (najwyższa płaszczyzna stopnia).
            climbCeilingY = Mathf.Max(refY, frontGroundY) + groundClearance + climbCeilingMargin;
            groundNormal = hit.normal;
            grounded = true;
        }
        else grounded = false;
    }

    void OnCollisionEnter(Collision collision) => RecordWallContact(collision);
    void OnCollisionStay(Collision collision) => RecordWallContact(collision);

    void RecordWallContact(Collision collision)
    {
        if (!airborne || fallen || controlLocked) return;
        Vector3 flatFwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        for (int i = 0; i < collision.contactCount; i++)
        {
            Vector3 n = collision.GetContact(i).normal;
            if (Mathf.Abs(n.y) < 0.35f)
            {
                n.y = 0f;
                if (n.sqrMagnitude > 0.01f)
                {
                    n.Normalize();
                    float into = Mathf.Max(0f, -Vector3.Dot(flatFwd, n));
                    float approachDeg = Mathf.Asin(Mathf.Clamp01(into)) * Mathf.Rad2Deg;
                    if (approachDeg > wallBounceMaxAngle) continue;

                    wallNormal = n;
                    wallApproachAngle = approachDeg;
                    wallContactTimer = wallBounceWindow;
                    return;
                }
            }
        }
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        if (jumpBufferTimer > 0f) jumpBufferTimer = Mathf.Max(0f, jumpBufferTimer - dt);
        if (jumpCooldownTimer > 0f) jumpCooldownTimer = Mathf.Max(0f, jumpCooldownTimer - dt);
        if (jumpAirTimer > 0f) jumpAirTimer = Mathf.Max(0f, jumpAirTimer - dt);
        if (wallContactTimer > 0f) wallContactTimer = Mathf.Max(0f, wallContactTimer - dt);
        if (wallBounceCooldownTimer > 0f) wallBounceCooldownTimer = Mathf.Max(0f, wallBounceCooldownTimer - dt);
        if (!wallJumpReady)
        {
            if (wallContactTimer <= 0f)
            {
                wallDetachTimer += dt;
                if (wallDetachTimer >= wallDetachResetTime) wallJumpReady = true;
            }
            else wallDetachTimer = 0f;
        }
        SampleGround();
        TrackSafePosition(dt);

        // Kolizje: jeśli fizyka wyhamowała ruch wzdłuż kierunku jazdy, przejmujemy tę prędkość.
        Vector3 vel = rb.linearVelocity;
        float actual = Vector3.Dot(vel, lastForward);

        // Wjazd na stopień/skos. Solver odchyla prędkość w górę wzdłuż skosu (jednorazowa strata ~cos(kąta)); gdybyśmy co
        // krok z powrotem ustawiali ruch poziomo i obcinali prędkość do składowej "do przodu", strata kumulowałaby się
        // i rower stawałby przed krawężnikiem. Dlatego, gdy prędkość jest odchylona w górę bardziej niż wynika ze stoku,
        // jedziemy dalej wzdłuż skosu. Warunek groundGap < próg kończy wspinanie, gdy rower dojedzie do poziomu podłoża
        // pod osiami kół (inaczej utrzymywałby kierunek "w górę" i unosił się coraz wyżej).
        climbing = false;
        if (grounded && !fallen && jumpAirTimer <= 0f && speed > 0.5f && rb.position.y < climbCeilingY - 0.005f)
        {
            float mag = vel.magnitude;
            bool geometric = groundGap < -stepClimbMinGap;
            bool deflected = mag > 0.5f && vel.y > 0.15f && vel.y / mag > groundTangent.y + stepClimbPitchMargin
                && groundGap < stepClimbTopMargin
                && Vector3.Dot(new Vector3(vel.x, 0f, vel.z), Quaternion.Euler(0f, yaw, 0f) * Vector3.forward) > 0.5f * mag;
            if (geometric || deflected)
            {
                float sinPitch = 0f;
                if (deflected) { actual = mag; sinPitch = vel.y / mag; }
                if (geometric) sinPitch = Mathf.Max(sinPitch, -groundGap * stepClimbGain);
                // przy zbliżaniu się do poziomu stopnia pochylenie maleje, żeby nie "wystrzelić" ponad krawędź
                float room = Mathf.Max(0.01f, climbCeilingY - rb.position.y);
                sinPitch = Mathf.Min(sinPitch, room * stepClimbGain);
                climbPitchSin = Mathf.Clamp(sinPitch, 0.05f, 0.8f);
                climbing = true;
            }
        }

        float before = speed;
        bool wallGrace = airborne && (wallContactTimer > 0f || wallBounceCooldownTimer > 0f);
        if (!wallGrace)
        {
            if (speed >= 0f) speed = Mathf.Min(speed, Mathf.Max(0f, actual) + 0.01f);
            else speed = Mathf.Max(speed, Mathf.Min(0f, actual) - 0.01f);
        }

        // Uderzenie z dużą utratą prędkości = upadek (w locie przy kontakcie ze ścianą dajemy szansę na wall-bounce).
        if (!fallen && !wallGrace && before - speed > crashSpeedLoss)
            Fall(FallKind.Collision, 1f, $"uderzenie, utrata {(before - speed) * 3.6f:0} km/h", before);

        if (controlLocked && !fallen)
        {
            // Koniec misji: rower sam wyhamowuje, bez napędu i skrętu.
            speed = Mathf.MoveTowards(speed, 0f, lockedBrakeDeceleration * dt);
            yawRate = 0f;
            gripLoad = 0f;
            Move(dt);
            return;
        }

        if (fallen)
        {
            // Leżący rower ślizga się po podłożu aż do zatrzymania; bez napędu i skrętu.
            speed = Mathf.MoveTowards(speed, 0f, slideDeceleration * dt);
            yawRate = 0f;
            gripLoad = 0f;
            Move(dt);
            return;
        }

        float drive = pedals != null ? pedals.GetDriveAcceleration(Mathf.Max(0f, speed)) : 0f;
        float brake = Braking ? brakeDeceleration : 0f;

        if (reverseHeld && speed <= reverseEngageSpeed && drive <= 0.01f)
        {
            // Cofanie (S): tylko z postoju – pedałowanie i przejazd do przodu mają pierwszeństwo.
            speed = Mathf.Max(speed - reverseAcceleration * dt, -maxReverseSpeed);
        }
        else if (speed < 0f)
        {
            // Toczenie się do tyłu (po puszczeniu S albo zjazd tyłem ze stoku): tarcie / hamulec / pedałowanie
            // wyhamowują ruch, a stok pod górę nadal ciągnie rower w tył.
            float pull = Mathf.Max(0f, -(drive + slopeAccel));
            float resist = brake + Mathf.Max(rollingResistance, reverseDrag - pull);
            speed = Mathf.Min(0f, speed + (drive + slopeAccel + resist) * dt);
            speed = Mathf.Max(speed, -maxRollBackSpeed);
        }
        else
        {
            float decel = rollingResistance + airDrag * speed * speed + brake + (sliding ? slideDrag : 0f);
            float next = speed + (drive - decel + slopeAccel) * dt;

            // Pod górę: gdy napęd nie wystarcza, a stok ciągnie mocniej niż trzyma rowerzysta (nogi, hamulec),
            // rower zatrzymuje się i zaczyna zjeżdżać tyłem.
            float pull = Mathf.Max(0f, -(drive + slopeAccel));
            if (next < 0f && pull > rollingResistance + brake + standstillHold)
                speed = Mathf.Max(next, -maxRollBackSpeed);
            else
                speed = Mathf.Clamp(next, 0f, maxSpeed);
        }

        // Model rowerowy na ziemi, a w locie płynny air control kierownicą.
        bool onGroundNow = grounded && !hovering && jumpAirTimer <= 0f;
        if (onGroundNow)
        {
            if (airborne)
            {
                landDip = Mathf.Clamp01(-lastAirVelY / 8f) * landDipAmount;
                if (groundTangent.y < -0.08f && lastAirVelY < -1.5f)
                {
                    speed = Mathf.Min(maxSpeed, speed + downhillLandBoost);
                    Logged?.Invoke($"land_boost v={speed * 3.6f:0.0}km/h");
                }
                airborne = false;
            }
            coyoteTimer = coyoteTime;
            airJumpsLeft = maxAirJumps;
            wallContactTimer = 0f;
            wallJumpReady = true;
            wallDetachTimer = 0f;
        }
        else
        {
            airborne = true;
            lastAirVelY = rb.linearVelocity.y;
            if (wallContactTimer <= 0f && wallBounceCooldownTimer <= 0f) preWallSpeed = speed;
            coyoteTimer = Mathf.Max(0f, coyoteTimer - dt);
        }

        float absSpeed = Mathf.Abs(speed);
        float handlebar = steering != null ? steering.Angle : 0f;
        float rawRate;
        if (airborne)
        {
            rawRate = Mathf.Clamp(handlebar / 55f, -1f, 1f) * airYawSpeed * Mathf.Deg2Rad;
            yawRate = rawRate;
            gripLoad = 0f;
            sliding = false;
            slip = Mathf.Max(0f, slip - dt / slipRecoverTime);
        }
        else
        {
            float delta = handlebar * steerRatio / (1f + absSpeed * speedSteerDamping);
            rawRate = speed / wheelbase * Mathf.Tan(delta * Mathf.Deg2Rad);
            float rate = rawRate;

            if (absSpeed > 0.1f)
            {
                float limit = maxLateralAccel / absSpeed;
                rate = Mathf.Clamp(rate, -limit, limit);
            }
            yawRate = rate;

            UpdateFallRisk(dt, rawRate, brake);
            if (fallen) { Move(dt); return; }
        }

        if (jumpBufferTimer > 0f && airborne && wallJumpReady && wallContactTimer > 0f && wallBounceCooldownTimer <= 0f)
        {
            // Wall-jump: bez obracania yaw i bez odpychania od ściany – tylko wybicie w górę i zachowanie pędu wzdłuż ściany.
            float quality = 1f - Mathf.Clamp01(wallApproachAngle / Mathf.Max(1f, wallBounceMaxAngle));
            float speedFactor = Mathf.Lerp(0.75f, 1.05f, quality);
            speed = Mathf.Clamp(Mathf.Max(speed, preWallSpeed * speedFactor) + wallBounceSpeedBoost * quality, 0f, maxSpeed);
            jumpBufferTimer = 0f;
            jumpCooldownTimer = jumpCooldown;
            wallBounceCooldownTimer = 0.25f;
            wallContactTimer = 0f;
            wallJumpReady = false;
            wallDetachTimer = 0f;
            jumpAirTimer = 0.12f;
            pendingJumpVelY = wallBounceUpSpeed * Mathf.Lerp(0.5f, 1f, quality);
            jumpPitch = jumpPitchKick;
            airJumpsLeft = maxAirJumps;
            climbing = false;
            wasClimbing = false;
            hovering = true;
            airborne = true;
            Logged?.Invoke($"wall_jump ang={wallApproachAngle:0}deg q={quality:0.00} v={speed * 3.6f:0.0}km/h");
        }
        else if (jumpBufferTimer > 0f && jumpCooldownTimer <= 0f)
        {
            bool groundJump = coyoteTimer > 0f;
            bool airJump = !groundJump && airJumpsLeft > 0;
            if (groundJump || airJump)
            {
                jumpBufferTimer = 0f;
                jumpCooldownTimer = jumpCooldown;
                jumpAirTimer = 0.12f;
                pendingJumpVelY = jumpSpeed;
                jumpPitch = jumpPitchKick;
                if (groundJump) coyoteTimer = 0f;
                else airJumpsLeft--;
                climbing = false;
                wasClimbing = false;
                hovering = true;
                airborne = true;
                Logged?.Invoke($"{(airJump ? "air_jump" : "jump")} v={speed * 3.6f:0.0}km/h");
            }
        }

        yaw += yawRate * Mathf.Rad2Deg * dt;
        Move(dt);
    }

    /// <summary>Poślizg / drift (zakręt + hamowanie dzielą przyczepność; zamiast upadku rower wchodzi w ślizg, z którego można wyjść).</summary>
    void UpdateFallRisk(float dt, float rawRate, float brake)
    {
        if (speed > minSlipSpeed)
        {
            float lateral = speed * Mathf.Abs(rawRate);
            gripLoad = Mathf.Sqrt(lateral * lateral + brake * brake) / slipLimit;
        }
        else gripLoad = 0f;

        if (sliding)
        {
            if (gripLoad > 0.85f && speed > minSlipSpeed)
            {
                slip = 1f;
                if (Mathf.Abs(rawRate) > 0.05f) slideSide = rawRate < 0f ? -1f : 1f;
            }
            else
            {
                slip = Mathf.Max(0f, slip - dt / slipRecoverTime);
                if (slip <= 0.25f || speed <= minSlipSpeed)
                {
                    sliding = false;
                    Logged?.Invoke($"slide_recover v={speed * 3.6f:0.0}km/h");
                }
            }
            return;
        }

        if (gripLoad > 1f) slip = Mathf.Min(1f, slip + dt / slipTime * Mathf.Min(gripLoad, 2f));
        else slip = Mathf.Max(0f, slip - dt / slipRecoverTime);

        if (slip >= 1f)
        {
            sliding = true;
            slideSide = Mathf.Abs(rawRate) > 0.05f ? (rawRate < 0f ? -1f : 1f) : (lean < 0f ? -1f : 1f);
            Logged?.Invoke($"slide_start v={speed * 3.6f:0.0}km/h");
        }
    }

    void Move(float dt)
    {
        Quaternion rotation = Quaternion.Euler(0f, yaw, 0f);
        Vector3 forward = rotation * Vector3.forward;

        rb.MoveRotation(rotation);
        rb.angularVelocity = Vector3.zero;

        // Na ziemi jedziemy wzdłuż stoku (prędkość ma składową pionową), w powietrzu zostaje fizyka.
        // Grawitację fizyki wyłączamy na ziemi: wpływ nachylenia liczymy sami (slopeAccel), a bez tego
        // grawitacja byłaby policzona dwa razy (pod górę rower tracił prędkość, a stojący zsuwał się po stoku).
        // Zawis: po podskoku na krawędzi rower bywa wyżej niż podłoże, ale promień wciąż "widzi" ziemię (do 0,7 m) –
        // wtedy spada normalną grawitacją, zamiast opadać z prędkością docisku (0,3 m/s).
        hovering = jumpAirTimer > 0f || (!climbing && groundGap > (hovering ? hoverExitHeight : hoverEnterHeight));
        bool onGround = grounded && !hovering;
        rb.useGravity = !onGround;
        Vector3 dir = onGround ? groundTangent : forward;
        if (climbing) dir = forward * Mathf.Sqrt(1f - climbPitchSin * climbPitchSin) + Vector3.up * climbPitchSin;
        Vector3 v = dir * speed;
        if (!onGround && wallContactTimer > 0f)
        {
            float intoWall = Vector3.Dot(v, wallNormal);
            if (intoWall < 0f) v -= wallNormal * intoWall;
        }
        if (pendingJumpVelY > 0f)
        {
            v.y = pendingJumpVelY;
            pendingJumpVelY = 0f;
        }
        else if (onGround && !climbing) v -= groundNormal * 0.3f;     // lekki docisk do podłoża, żeby nie odbijać się na nierównościach
        else if (!climbing)
        {
            v.y = rb.linearVelocity.y;
            // Przy małej prędkości tłumimy wybicie po krawężniku, ale przy pędzie (rampLaunchSpeed) pozwalamy na naturalne wybicie z rampy.
            if (wasClimbing && speed < rampLaunchSpeed) v.y = Mathf.Min(v.y, 0.3f);
        }
        wasClimbing = climbing;
        rb.linearVelocity = v;
        lastForward = dir;
    }

    void Fall(FallKind kind, float side, string description, float atSpeed)
    {
        if (kind != FallKind.Slip)
        {
            // Rower staje na przednim kole i przewraca się na stronę, w którą była skręcona kierownica / przechylony,
            // a przy jeździe na wprost – na losową.
            float steer = steering != null ? steering.Angle : 0f;
            if (Mathf.Abs(steer) > 3f) side = steer;
            else if (Mathf.Abs(lean) > 3f) side = lean;
            else side = Random.value < 0.5f ? -1f : 1f;
        }

        fallen = true;
        FallCount++;
        fallKind = kind;
        fallSide = side < 0f ? -1f : 1f;
        fallSeverity = Mathf.Clamp01((atSpeed - crashSpeedLoss) / Mathf.Max(0.1f, fullSeverityImpactSpeed - crashSpeedLoss));
        downTimer = 0f;
        standProgress = 0f;
        standSmooth = 0f;
        fallClock = 0f;
        slip = 0f;
        gripLoad = 0f;
        sliding = false;
        Braking = false;
        reverseHeld = false;
        jumpBufferTimer = jumpCooldownTimer = jumpAirTimer = coyoteTimer = 0f;
        wallContactTimer = wallBounceCooldownTimer = 0f;
        wallJumpReady = true;
        wallDetachTimer = 0f;
        airJumpsLeft = 0;
        airborne = false;
        pendingJumpVelY = 0f;
        jumpPitch = landDip = lastAirVelY = preWallSpeed = 0f;
        fallText = description;

        if (pedals != null)
        {
            pedals.Interrupt(fallStaminaLoss);
            pedals.enabled = false;
        }
        if (steering != null)
        {
            steering.ResetSteering();
            steering.enabled = false;
        }

        Logged?.Invoke($"fall {kind} v={atSpeed * 3.6f:0.0}km/h {description}");
    }

    void StandUp()
    {
        fallen = false;
        standProgress = 0f;
        // lean zostaje: wygasa płynnie razem z wizualnym podnoszeniem się
        if (pedals != null) pedals.enabled = !controlLocked;
        if (steering != null) steering.enabled = !controlLocked;
        Logged?.Invoke($"stand_up lay={downTimer:0.0}s");
    }

    void Update()
    {
        if (Time.timeScale == 0f) return;     // pauza (np. okno pomocy)
        float dt = Time.deltaTime;
        if (steering != null) steering.Speed = Mathf.Abs(speed);
        if (pedals != null) pedals.Speed = Mathf.Max(0f, speed);

        var kb = Keyboard.current;
        reverseHeld = !fallen && !controlLocked && GameSettings.IsPressed(kb, GameAction.Reverse);

        if (fallen)
        {
            // Wstawanie: przytrzymaj Spację (po minimalnym czasie leżenia i gdy rower prawie stoi).
            downTimer += dt;
            bool hold = !controlLocked && GameSettings.IsPressed(kb, GameAction.Jump) && CanStandUp;
            if (hold) standProgress += dt / standUpTime;
            else standProgress = Mathf.Max(0f, standProgress - dt / standUpTime * 1.5f);
            if (standProgress >= 1f) StandUp();
        }
        else if (controlLocked)
        {
            Braking = false;
        }
        else
        {
            // Hamulec (Lewy Alt), skok (Spacja) i zmiana biegu (Shift = cięższy, Ctrl = lżejszy; jeden klik = jeden bieg) – bez trzymania uchwytu.
            Braking = GameSettings.IsPressed(kb, GameAction.Brake);
            if (GameSettings.WasPressed(kb, GameAction.Jump)) jumpBufferTimer = 0.12f;

            if (kb != null && pedals != null)
            {
                int dir = 0;
                if (GameSettings.WasPressed(kb, GameAction.GearHeavier)) dir += 1;
                if (GameSettings.WasPressed(kb, GameAction.GearLighter)) dir -= 1;
                if (dir != 0) pedals.Shift(dir);
            }
        }

        if (GameSettings.WasPressed(kb, GameAction.Restart))
        {
            // Ktoś (np. menedżer misji) może przejąć restart i zrestartować całą grę; bez subskrybenta – tylko rower.
            if (RestartRequested != null) RestartRequested.Invoke();
            else ResetBike();
        }
        if (transform.position.y < -10f) ResetBike();

        // Obrót kół.
        float spin = speed / wheelRadius * Mathf.Rad2Deg * dt;
        for (int i = 0; i < spinningWheels.Length; i++)
            if (spinningWheels[i] != null) spinningWheels[i].Rotate(spin, 0f, 0f, Space.Self);

        // Przechył wynikający z przyspieszenia dośrodkowego: tan(lean) = v * omega / g
        // Podczas leżenia przechył jest "zamrożony" – przewracanie startuje płynnie od aktualnego przechyłu.
        if (!fallen)
        {
            float targetLean = Mathf.Atan(speed * yawRate / 9.81f) * Mathf.Rad2Deg;
            if (sliding) targetLean += slideSide * slideExtraLean;
            targetLean = Mathf.Clamp(targetLean, -(maxLean + slideExtraLean), maxLean + slideExtraLean);
            lean = Mathf.Lerp(lean, targetLean, 1f - Mathf.Exp(-leanSharpness * dt));
        }

        // Wizualne przewrócenie.
        //  • Poślizg: przechył płynnie dochodzi do leżenia na boku (przyspiesza jak swobodny spadek).
        //  • Uderzenie / przewrócenie przez kierownicę: rower staje na przedniej oponie (tył unosi się, ruch zwalnia
        //    przy szczycie), po czym przewraca się na bok (przyspiesza), a pochylenie do przodu częściowo wraca.
        // Wstawanie unosi widok do połowy drogi, a po wstaniu wszystko płynnie wraca do pionu.
        if (fallen)
        {
            fallClock += dt;
            standSmooth = Mathf.Lerp(standSmooth, standProgress, 1f - Mathf.Exp(-10f * dt));
            float stand = 1f - 0.45f * standSmooth;

            if (fallKind == FallKind.Slip)
            {
                float t = Mathf.Clamp01(fallClock / Mathf.Max(0.05f, fallDuration));
                pitchAmt = 0f;
                rollAmt = t * t * stand;
            }
            else
            {
                float up = Mathf.Clamp01(fallClock / Mathf.Max(0.05f, frontStandTime));
                up = 1f - (1f - up) * (1f - up);
                float topple = Mathf.Clamp01((fallClock - frontStandTime * 0.9f) / Mathf.Max(0.05f, toppleTime));
                float rolled = topple * topple;
                pitchAmt = up * (1f - 0.7f * rolled) * stand;
                rollAmt = rolled * stand;
            }
        }
        else
        {
            float k = 1f - Mathf.Exp(-5f * dt);
            standSmooth = Mathf.Lerp(standSmooth, 0f, k);
            pitchAmt = Mathf.Lerp(pitchAmt, 0f, k);
            rollAmt = Mathf.Lerp(rollAmt, 0f, k);
            if (pitchAmt < 0.001f) pitchAmt = 0f;
            if (rollAmt < 0.001f) rollAmt = 0f;
        }
        fallAmount = Mathf.Max(pitchAmt, rollAmt);

        float maxPitch = Mathf.Lerp(frontStandMinPitch, frontStandPitch, fallSeverity);
        // Pochylenie roweru na stoku (łagodzone, żeby kamera nie "pływała"): pod górę patrzymy w górę.
        float slopeTarget = grounded && !fallen ? -Mathf.Asin(Mathf.Clamp(groundTangent.y, -1f, 1f)) * Mathf.Rad2Deg * 0.6f : 0f;
        slopePitch = Mathf.Lerp(slopePitch, slopeTarget, 1f - Mathf.Exp(-4f * dt));
        jumpPitch = Mathf.Lerp(jumpPitch, 0f, 1f - Mathf.Exp(-7f * dt));
        landDip = Mathf.Lerp(landDip, 0f, 1f - Mathf.Exp(-12f * dt));
        if (viewCamera != null && baseFov > 1f)
        {
            float targetFov = baseFov + (fallen ? 0f : speedFovBoost * Mathf.Clamp01(Speed / Mathf.Max(1f, fovMaxSpeed)));
            viewCamera.fieldOfView = Mathf.Lerp(viewCamera.fieldOfView, targetFov, 1f - Mathf.Exp(-5f * dt));
        }
        float pitch = (fallKind == FallKind.Slip ? 0f : maxPitch * pitchAmt) + slopePitch + (fallen ? 0f : jumpPitch);
        float tilt = Mathf.Lerp(lean, fallSide * fallRoll, rollAmt);

        // Dodatni lean = w prawo = ujemny obrót wokół osi Z (układ lewoskrętny Unity).
        // Kamera jest dzieckiem leanPivot, więc przechyla się razem z rowerem
        // i kierownica stoi w tym samym miejscu na ekranie.
        if (leanPivot != null)
        {
            Quaternion q = Quaternion.Euler(pitch, 0f, -tilt);
            leanPivot.localRotation = q;

            // Przy staniu na przednim kole obrót odbywa się wokół przedniej opony (nie środka roweru).
            if (fallKind != FallKind.Slip && fallKind != FallKind.None && fallAmount > 0f)
            {
                var pivotPoint = new Vector3(0f, 0f, frontContactZ);
                leanPivot.localPosition = pivotPoint - q * pivotPoint;
            }
            else leanPivot.localPosition = Vector3.zero;
        }
    }

    void LateUpdate()
    {
        if (cameraTf == null) return;

        // Kamera wraca na swoje miejsce, a podczas upadku jest cofana przed przeszkodą
        // (bez tego głowa przenika przez ścianę, gdy rower przechyla się do przodu).
        cameraTf.localPosition = cameraBaseLocalPos - Vector3.up * landDip;
        if (fallAmount < 0.01f) return;

        Vector3 origin = transform.TransformPoint(cameraRestLocalToRoot);
        Vector3 desired = cameraTf.position;
        Vector3 toCam = desired - origin;
        float dist = toCam.magnitude;
        if (dist < 0.01f) return;

        Vector3 dir = toCam / dist;
        int n = Physics.SphereCastNonAlloc(origin, cameraRadius, dir, camHits, dist, ~0, QueryTriggerInteraction.Ignore);
        float nearest = dist;
        for (int i = 0; i < n; i++)
        {
            var h = camHits[i];
            if (h.collider.attachedRigidbody == rb || h.collider.transform.IsChildOf(transform)) continue;
            if (h.distance < nearest) nearest = h.distance;
        }
        if (nearest < dist) cameraTf.position = origin + dir * nearest;
    }

    public void ResetBike()
    {
        HasPedaled = false;
        speed = 0f;
        reverseHeld = false;
        yaw = startYaw;
        yawRate = 0f;
        lean = 0f;
        fallen = false;
        fallAmount = pitchAmt = rollAmt = 0f;
        fallClock = 0f;
        standSmooth = 0f;
        standProgress = 0f;
        hasSafe = false;
        groundedTime = 0f;
        slip = gripLoad = 0f;
        sliding = false;
        Braking = false;
        jumpBufferTimer = jumpCooldownTimer = jumpAirTimer = coyoteTimer = 0f;
        wallContactTimer = wallBounceCooldownTimer = 0f;
        wallJumpReady = true;
        wallDetachTimer = 0f;
        airJumpsLeft = maxAirJumps;
        airborne = false;
        pendingJumpVelY = 0f;
        jumpPitch = landDip = lastAirVelY = preWallSpeed = 0f;
        if (viewCamera != null && baseFov > 1f) viewCamera.fieldOfView = baseFov;
        lastForward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        rb.position = startPosition;
        rb.rotation = Quaternion.Euler(0f, yaw, 0f);
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        if (pedals != null) { pedals.enabled = !controlLocked; pedals.ResetState(); }
        if (steering != null) { steering.enabled = !controlLocked; steering.ResetSteering(); }
    }
}
