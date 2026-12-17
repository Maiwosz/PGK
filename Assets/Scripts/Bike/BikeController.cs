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
    public enum FallKind { None, Collision, Slip, Shot }

    [Header("Referencje")]
    [SerializeField] PedalDrive pedals;
    [SerializeField] HandlebarSteering steering;
    [SerializeField] Transform leanPivot;
    [SerializeField] Transform[] spinningWheels;

    [Header("Jeździec")]
    [Tooltip("Kapsułka tułowia i głowy z prefaba roweru; wyłączana na czas leżenia po upadku.")]
    [SerializeField] CapsuleCollider riderCollider;

    [Header("Geometria")]
    [SerializeField] float wheelbase = 1.12f;
    [SerializeField] float wheelRadius = 0.34f;

    [Header("Opory i hamulec")]
    [SerializeField] float rollingResistance = 0.08f;   // m/s^2
    [SerializeField] float airDrag = 0.0035f;           // m/s^2 na (m/s)^2
    [SerializeField] float maxSpeed = 25f;

    [Header("Hamulec (S)")]
    [Tooltip("Hamowanie przy wciśniętym hamulcu (m/s^2). Dawniej przód 6,5 + tył 3,5 po jednym na uchwyt.")]
    [SerializeField] float brakeDeceleration = 8f;

    [Header("Skok (Spacja)")]
    [Tooltip("Prędkość pionowa przy skoku (m/s).")]
    [SerializeField] float jumpSpeed = 5.2f;
    [Tooltip("Minimalny odstęp (s) między kolejnymi skokami.")]
    [SerializeField] float jumpCooldown = 0.2f;
    [Tooltip("Czas (s) po zjechaniu z krawędzi, w którym nadal można się wybić (coyote time).")]
    [SerializeField] float coyoteTime = 0.14f;
    [Tooltip("Liczba dodatkowych skoków w powietrzu (0 = pojedynczy skok, 1 = podwójny skok).")]
    [SerializeField] int maxAirJumps = 1;
    [Tooltip("Prędkość obrotu roweru w locie (stopnie/s) przy pełnym skręcie kierownicy.")]
    [SerializeField] float airYawSpeed = 110f;

    [Header("Dash (pełny pasek = jeden zryw)")]
    [Tooltip("Prędkość (m/s) podczas dasha. Gdy jedziemy już szybciej, dash jej nie obniża.")]
    [SerializeField] float dashVelocity = 28f;
    [Tooltip("Ile trwa dash (s). W powietrzu i na ścianie na ten czas nie działa grawitacja.")]
    [SerializeField] float dashTime = 0.22f;
    [Tooltip("Ile prędkości (m/s) ponad tę sprzed dasha zostaje po jego zakończeniu.")]
    [SerializeField] float dashExitBoost = 5f;
    [Tooltip("Dodatkowe poszerzenie pola widzenia (stopnie) podczas dasha.")]
    [SerializeField] float dashFovKick = 14f;

    [Header("Parkour – jazda po ścianie (wallride) i wall-jump")]
    [Tooltip("Maksymalny kąt natarcia na ścianę (stopnie), przy którym rower wjeżdża na ścianę; powyżej = normalne zderzenie.")]
    [SerializeField, Range(10f, 80f)] float wallBounceMaxAngle = 55f;
    [Tooltip("Przechył roweru i kamery od ściany (stopnie) podczas jazdy po niej. Skok od ściany leci wzdłuż przechylonej osi, " +
             "więc ten kąt decyduje o proporcji: mniejszy = bardziej w górę, większy = mocniej od ściany.")]
    [SerializeField, Range(0f, 45f)] float wallTiltAngle = 20f;
    [Tooltip("Największe nachylenie toru jazdy po ścianie (stopnie) przy pełnym skręcie kierownicy: w stronę ściany = w górę, od ściany = w dół.")]
    [SerializeField, Range(10f, 85f)] float wallMaxPitch = 60f;
    [Tooltip("Jak szybko (stopnie/s) tor jazdy po ścianie obraca się w górę / w dół za kierownicą.")]
    [SerializeField] float wallPitchRate = 140f;
    [Tooltip("Ile grawitacji działa na pęd podczas jazdy po ścianie: 1 = pełna zamiana prędkości na wysokość (pod górę zwalnia, w dół przyspiesza).")]
    [SerializeField, Range(0f, 2f)] float wallGravityScale = 1f;
    [Tooltip("Ile napędu z pedałów działa na ścianie (1 = jak na ziemi). Pod stromą górę grawitacja i tak wygrywa.")]
    [SerializeField, Range(0f, 1.5f)] float wallDriveScale = 1f;
    [Tooltip("Opór toczenia po ścianie (m/s^2).")]
    [SerializeField] float wallFriction = 0.08f;
    [Tooltip("Od tej prędkości (m/s) rower w ogóle nie opada na ścianie; wolniej – opada tym szybciej, im wolniej jedzie.")]
    [SerializeField] float wallHoldSpeed = 10f;
    [Tooltip("Prędkość opadania (m/s) na ścianie przy zerowej prędkości jazdy; maleje z kwadratem prędkości do zera przy wallHoldSpeed.")]
    [SerializeField] float wallSlideMaxSpeed = 7f;
    [Tooltip("Jak mocno każda ocena pedałowania zmienia przyczepność na ścianie (0..1; większe = szybciej reaguje na ostatnie ruchy).")]
    [SerializeField, Range(0.05f, 1f)] float wallPedalResponse = 0.4f;
    [Tooltip("Ile sekund bez nowego ruchu pedałem przyczepność z pedałowania się trzyma (np. lot przed wjazdem na ścianę).")]
    [SerializeField] float wallPedalGrace = 0.8f;
    [Tooltip("W ile sekund przyczepność z pedałowania spada od pełnej do zera, gdy gracz przestał pedałować.")]
    [SerializeField] float wallPedalDecay = 1.5f;
    [Tooltip("Ile sekund po zjechaniu z końca ściany skok od niej jeszcze działa (coyote time ściany).")]
    [SerializeField] float wallCoyoteTime = 0.12f;
    [Tooltip("Jak bardzo (stopnie) kamera unosi się / opuszcza za torem jazdy po ścianie (część nachylenia toru).")]
    [SerializeField, Range(0f, 1f)] float wallViewPitch = 0.5f;
    [Tooltip("Wytracanie (1/s) bocznej prędkości odbicia od ściany w locie.")]
    [SerializeField] float wallPushAirDrag = 0.4f;

    [Header("Parkour – asysta ściany (jak w Titanfall)")]
    [Tooltip("Na ile sekund do przodu przewidujemy tor lotu, szukając ściany. 0 = bez asysty.")]
    [SerializeField, Range(0f, 1f)] float wallAssistHorizon = 0.4f;
    [Tooltip("Zasięg bocznych czujników (m): wykrywają ścianę, wzdłuż której lecimy równolegle (tor jej nie przecina).")]
    [SerializeField] float wallSenseRange = 1.3f;
    [Tooltip("Promień kuli, którą sprawdzamy tor lotu (m) – szerokość roweru.")]
    [SerializeField] float wallAssistRadius = 0.3f;
    [Tooltip("Zasięg magnesu (m): bliżej ściany rower jest do niej przyciągany.")]
    [SerializeField] float wallMagnetRange = 1.5f;
    [Tooltip("Największa prędkość przyciągania do ściany (m/s), tylko poziomo. 0 = bez magnesu.")]
    [SerializeField] float wallMagnetSpeed = 3f;
    [Tooltip("Z tej odległości (m) rower przykleja się do ściany od razu, bez czekania na kolizję.")]
    [SerializeField] float wallAttachDistance = 0.7f;
    [Tooltip("Skręt kierownicą od ściany mocniejszy niż ten (stopnie) wyłącza asystę – zawsze da się ścianę ominąć.")]
    [SerializeField] float wallAssistSteerRelease = 10f;
    [Tooltip("Przyciąganie działa tylko, gdy przód roweru jest skierowany w stronę ściany co najmniej o ten kąt (stopnie).")]
    [SerializeField] float wallAssistAimAngle = 5f;
    [Tooltip("Ile ściany (m) musi być przed rowerem, żeby się do niej przykleić. Odrzuca drzewka, słupy i końcówki ścian.")]
    [SerializeField] float wallMinLength = 1.8f;
    [Tooltip("Wypukłości i wnęki do tej głębokości (m) są wygładzane – rower jedzie po ogólnym kształcie ściany.")]
    [SerializeField] float wallBumpTolerance = 0.25f;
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

    [Header("Jazda na pociągu")]
    [Tooltip("Jak szybko (m/s²) rower przejmuje prędkość wagonu po wylądowaniu i oddaje ją po zjechaniu na ziemię.")]
    [SerializeField] float carryGrip = 60f;
    [Tooltip("Prędkość (m/s) zsuwania w bok z dachu po przewróceniu się na pociągu.")]
    [SerializeField] float fallSlideOffSpeed = 4f;

    [Header("Wytracanie nadmiaru prędkości")]
    [Tooltip("Do tej prędkości (m/s; 8,33 = 30 km/h) rower toczy się z normalnymi, słabymi oporami.")]
    [SerializeField] float coastLimit = 8.33f;
    [Tooltip("Jak mocno zbijana jest nadwyżka ponad próg: spadek (m/s²) = nadwyżka (m/s) × ta wartość.")]
    [SerializeField] float overspeedDamping = 1.6f;

    [Header("Prędkość z pedałów")]
    [Tooltip("Mnożnik siły pedałów na ziemi. Przy 1 rower dochodził tylko do ok. 27 km/h.")]
    [SerializeField] float pedalPower = 1.4f;
    [Tooltip("Od tej prędkości (m/s; 8,33 = 30 km/h) siła pedałów zaczyna wygasać...")]
    [SerializeField] float pedalFadeStart = 8.33f;
    [Tooltip("...a od tej (m/s; 9,17 = 33 km/h) pedały już nie pchają. Szybciej da się tylko dashem, hakiem albo z górki.")]
    [SerializeField] float pedalTopSpeed = 9.17f;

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
    // Prędkość narzucona z zewnątrz (np. przyciąganie hakiem); null = normalna jazda. Patrz SetExternalVelocity.
    Vector3? externalVelocity;
    Vector3 externalFacing;
    float externalTurnRate;      // stopnie/s
    // Uwięź (np. lina haka): rower nie może się oddalić od punktu zaczepienia dalej niż tetherLength. Patrz SetTether.
    Vector3? tetherAnchor;
    float tetherLength;
    Vector3 groundTangent = Vector3.forward;
    Vector3 groundNormal = Vector3.up;
    float slopeAccel;
    float slopePitch;
    bool grounded;
    // Ruch podłoża (pociąg): cała logika jazdy liczy się względem niego, do prędkości fizycznej tylko go dodajemy.
    TrainController train;
    Rigidbody groundBody;
    Transform carrierCar;         // wagon pod kołami (null = nieruchome podłoże albo lot)
    Vector3 carry;                // przejęta prędkość podłoża (pozioma)
    bool carryLocked = true;      // true = prędkość już w pełni przejęta, tylko ją śledzimy
    Vector3 slideOff;             // zsuwanie z dachu po upadku
    Vector3 startPosition;

    [Header("Zabezpieczenie przed wypadnięciem z mapy")]
    [Tooltip("Wysokość (m, świat), poniżej której rower uznajemy za wypadnięty z mapy i wraca na ostatnie pewne miejsce. " +
             "Musi leżeć poniżej najniższego miejsca mapy (obecnie ok. -104 m), żeby nie przeszkadzać w parkourze.")]
    [SerializeField] float fallOutY = -120f;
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

    [Header("Wybicie z ziemi (żeby nierówności nie wyrzucały w górę)")]
    [Tooltip("Z jakiego odcinka (m) liczone jest nachylenie, od którego zależy prędkość w górę po oderwaniu od ziemi.")]
    [SerializeField] float liftSlopeDistance = 2f;
    [Tooltip("Tyle (m/s) w górę zostaje zawsze, nawet z płaskiego terenu (lekki podskok na wyboju).")]
    [SerializeField] float minLiftSpeed = 0.8f;
    [Tooltip("Do tej prędkości pionowej (m/s) wjazd na próg jest pełny; szybciej jadąc wjeżdża się łagodniejszym torem.")]
    [SerializeField] float climbMaxUpSpeed = 3.5f;

    readonly System.Collections.Generic.Queue<Vector2> groundTrack = new System.Collections.Generic.Queue<Vector2>();  // (droga, wysokość podłoża)
    Vector3 trackLastPos;
    float trackDistance, groundRise, liftWindow, groundRefY;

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
    float dashBufferTimer;     // wciśnięcie dasha czeka chwilę na krok fizyki
    float dashTimer;           // > 0: trwa dash
    float dashSpeed;           // prędkość w trakcie dasha
    float dashExitSpeed;       // prędkość po dashu
    bool dashStarted;          // pierwszy krok dasha: fizyka ma jeszcze starą prędkość, to nie zderzenie
    bool controlLocked;
    float jumpBufferTimer;
    float jumpCooldownTimer;
    float jumpAirTimer;
    float coyoteTimer;
    int airJumpsLeft;
    bool airborne;
    float pendingJumpVelY;
    float wallContactTimer;        // > 0: niedawny kontakt ze ścianą (coyote time ściany)
    float wallBounceCooldownTimer; // > 0: zaraz po wall-jumpie – ignorujemy ścianę i nie liczymy zderzenia
    bool onWall;                   // przyklejony do ściany (jazda po niej)
    Vector3 wallAlong;             // poziomy kierunek jazdy wzdłuż ściany (stały podczas jednej jazdy)
    float wallPitch;               // nachylenie toru jazdy po ścianie (stopnie, + = w górę)
    float wallSpeed;               // prędkość wzdłuż toru po ścianie (m/s)
    float wallSlideFall;           // prędkość zsuwania się w dół (m/s) po utracie przyczepności
    float wallDistance;            // odstęp środka roweru od ściany, utrzymywany podczas jazdy
    float wallViewPitchSmooth;     // wizualne uniesienie kamery za torem
    readonly RaycastHit[] wallHits = new RaycastHit[8];
    bool wallAhead;                // asysta: ściana na torze lotu albo tuż obok
    Vector3 aheadNormal;
    float aheadSide;               // jak wallSide, dla przewidzianej ściany
    float aheadFactor;             // 0..1: jak blisko kontaktu (do przechyłu przed dotknięciem)
    float aheadDistance;           // pozioma odległość od płaszczyzny ściany (m)
    float aheadAngle;              // kąt natarcia na przewidzianą ścianę
    Vector3 magnetVel;             // poziome przyciąganie do ściany w tym kroku
    float wallSide;                // +1 = ściana po lewej (przechył w prawo), -1 = po prawej
    Vector3 wallNormal;
    float wallApproachAngle;
    float preWallSpeed;
    Vector3 airPush;               // boczna prędkość po odbiciu od ściany (w locie, zanika powoli)
    float lastWallContact = -1f;   // Time.fixedTime ostatniego kontaktu

    /// <summary>Rower jedzie po ścianie (dla dźwięku, HUD).</summary>
    public bool OnWall => onWall;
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

    Transform cameraTf;
    Vector3 cameraBaseLocalPos;
    Vector3 cameraRestLocalToRoot;
    readonly RaycastHit[] camHits = new RaycastHit[8];
    readonly RaycastHit[] groundHits = new RaycastHit[16];

    public float Speed => Mathf.Max(0f, speed);
    public float SpeedKmh => speed * 3.6f;
    public bool Reversing => speed < -0.05f;
    public float YawRate => yawRate;
    public float Lean => lean;
    public bool Braking { get; private set; }
    public bool Dashing => dashTimer > 0f;
    public bool Airborne => airborne;
    public int AirJumpsLeft => airJumpsLeft;

    public bool ControlLocked
    {
        get => controlLocked;
        set
        {
            controlLocked = value;
            if (value) { Braking = reverseHeld = false; jumpBufferTimer = dashBufferTimer = dashTimer = 0f; }
            if (pedals != null) pedals.enabled = !value && !fallen;
            if (steering != null) { if (value) steering.ResetSteering(); steering.enabled = !value && !fallen; }
        }
    }
    public int FallCount { get; private set; }
    public bool Fallen => fallen;
    public FallKind LastFallKind => fallKind;
    public string FallText => fallText;
    public float StandProgress => standProgress;
    public bool CanStandUp => fallen && downTimer >= minDownTime && Mathf.Abs(speed) < 0.5f;
    public float GripLoad => gripLoad;
    public float FallRisk => Mathf.Clamp01(slip);
    public bool Sliding => sliding;
    public string RiskLabel => sliding ? "ŚLIZG" : "POŚLIZG";

    public event System.Action<string> Logged;
    public event System.Action RestartRequested;

    /// <summary>Przyczepność do ściany z jakości pedałowania 0..1 (płynna średnia ostatnich ocen).</summary>
    public float PedalGrip => pedalGrip;
    float pedalGrip;
    float lastPedalJudge = -10f;

    void OnPedalJudged(PedalDrive.Foot foot, PedalDrive.Judgement judgement, float error, float multiplier)
    {
        float score;
        switch (judgement)
        {
            case PedalDrive.Judgement.Perfect: score = 1f; break;
            case PedalDrive.Judgement.Good:
            case PedalDrive.Judgement.Start: score = 0.7f; break;
            case PedalDrive.Judgement.Early:
            case PedalDrive.Judgement.Late: score = 0.35f; break;
            case PedalDrive.Judgement.Mash:
            case PedalDrive.Judgement.WrongFoot: score = 0f; break;
            default: return;
        }
        pedalGrip = Mathf.Lerp(pedalGrip, score, wallPedalResponse);
        lastPedalJudge = Time.time;
    }

    /// <summary>Bez nowych ruchów pedałem (po okresie łaski) przyczepność z pedałowania powoli spada do zera.</summary>
    void DecayPedalGrip(float dt)
    {
        if (Time.time - lastPedalJudge > wallPedalGrace)
            pedalGrip = Mathf.MoveTowards(pedalGrip, 0f, dt / Mathf.Max(0.05f, wallPedalDecay));
    }

    void OnDestroy()
    {
        if (pedals != null) pedals.Judged -= OnPedalJudged;
    }

    void Awake()
    {
        if (pedals != null) pedals.Judged += OnPedalJudged;
        rb = GetComponent<Rigidbody>();
        train = FindFirstObjectByType<TrainController>();
        if (!TryGetComponent<FreeLook>(out _)) gameObject.AddComponent<FreeLook>();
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

    void TrackSafePosition(float dt)
    {
        if (grounded && groundNormal.y > 0.7f)
        {
            groundedTime += dt;
            if (groundedTime > 0.75f) { safePosition = rb.position; safeYaw = yaw; hasSafe = true; }
        }
        else groundedTime = 0f;

        // Tylko bezwzględny próg pod mapą – długi lot czy zeskok z wysoka w parkourze niczego nie resetuje.
        if (rb.position.y < fallOutY)
        {
            if (!hasSafe) { ResetBike(); return; }
            rb.position = safePosition + Vector3.up * 0.1f;
            rb.rotation = Quaternion.Euler(0f, safeYaw, 0f);
            rb.linearVelocity = Vector3.zero;
            ClearCarry();
            yaw = safeYaw;
            speed = 0f;
            lastForward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            groundedTime = 0f;
            onWall = false;
            wallContactTimer = 0f;
            airPush = Vector3.zero;
            rb.useGravity = true;
            Logged?.Invoke("fall_out_recover");
        }
    }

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
                float rawSlope = Vector3.Dot(Physics.gravity, accelDir);
                slopeAccel = rawSlope * (rawSlope < 0f ? uphillInfluence : downhillInfluence);
            }
            float refY = hit.point.y;
            if (GroundRay(rb.position + flat * wheelAxleFront + Vector3.up * 0.5f, 1.2f, out RaycastHit fw)) refY = Mathf.Max(refY, fw.point.y);
            if (GroundRay(rb.position - flat * wheelAxleRear + Vector3.up * 0.5f, 1.2f, out RaycastHit rw)) refY = Mathf.Max(refY, rw.point.y);
            groundGap = rb.position.y - refY - groundClearance - tireRadius * (1f / Mathf.Max(0.5f, hit.normal.y) - 1f);
            climbCeilingY = Mathf.Max(refY, frontGroundY) + groundClearance + climbCeilingMargin;
            groundRefY = refY;
            groundNormal = hit.normal;
            groundBody = hit.collider.attachedRigidbody;
            grounded = true;
        }
        else grounded = false;
    }

    // ------------------------------------------------------------ jazda na pociągu

    /// <summary>Prędkość względem tego, po czym jedziemy.</summary>
    Vector3 LocalVelocity => rb.linearVelocity - carry;

    /// <summary>
    /// Zmienia układ odniesienia, zachowując pęd: o ile rośnie przejęta prędkość wzdłuż roweru, o tyle maleje jazda
    /// względem podłoża (nie poniżej zera – koła łapią dach), a po zjechaniu z pociągu pęd przechodzi w prędkość jazdy.
    /// </summary>
    void SetCarry(Vector3 next)
    {
        Vector3 delta = next - carry;
        carry = next;
        float along = Vector3.Dot(delta, Quaternion.Euler(0f, yaw, 0f) * Vector3.forward);
        speed = Mathf.Clamp(speed - along, Mathf.Min(speed, 0f), Mathf.Max(speed, maxSpeed));
    }

    /// <summary>
    /// Na ziemi nadwyżka ponad próg szybko się przepala (bez względu na to, skąd się wzięła: dash, hak, pociąg, zjazd).
    /// Pedały spokojnie dowożą do progu i wygasają tuż nad nim (patrz pedalFadeStart / pedalTopSpeed). Na dachu i w locie nic się nie dzieje.
    /// </summary>
    void LimitCoasting(float dt)
    {
        if (speed <= coastLimit || !grounded || airborne || carrierCar != null || fallen || dashTimer > 0f) return;
        speed = coastLimit + (speed - coastLimit) * Mathf.Exp(-overspeedDamping * dt);   // im bliżej progu, tym łagodniej
    }

    void UpdateCarry(float dt)
    {
        if (Towed)
        {
            // Holowanie: lina przekazuje pęd pociągu, także po ziemi.
            carrierCar = null;
            carryLocked = false;
            SetCarry(Vector3.MoveTowards(carry, tetherVelocity, TowAcceleration * dt));
            return;
        }
        if (!grounded)
        {
            // W locie pęd zostaje (skok nad dachem nie gubi pociągu).
            carrierCar = null;
            carryLocked = false;
            return;
        }

        Vector3 target = Vector3.zero;
        float turn = 0f;
        Transform car = null;
        bool onCar = train != null && train.TryGetPointMotion(groundBody, rb.position, out target, out turn, out car);
        if (onCar != (carrierCar != null)) carryLocked = false;
        carrierCar = onCar ? car : null;
        if (!onCar && fallen) slideOff = Vector3.zero;   // zsunął się na ziemię

        if (onCar) yaw += turn * dt;                      // obracamy się razem z wagonem na łukach
        if (carryLocked) carry = target;
        else
        {
            SetCarry(Vector3.MoveTowards(carry, target, carryGrip * dt));
            carryLocked = (carry - target).sqrMagnitude < 0.01f;
        }
    }

    /// <summary>Ruch ściany: wagon niesie, wszystko inne stoi.</summary>
    Vector3 WallMotion(RaycastHit hit, out float yawRateDeg)
    {
        yawRateDeg = 0f;
        if (train != null && train.TryGetPointMotion(hit.collider.attachedRigidbody, hit.point, out Vector3 v, out yawRateDeg, out _)) return v;
        return Vector3.zero;
    }

    void ClearCarry()
    {
        carry = slideOff = Vector3.zero;
        carrierCar = null;
        carryLocked = true;
    }

    void OnCollisionEnter(Collision collision) => RecordWallContact(collision);
    void OnCollisionStay(Collision collision) => RecordWallContact(collision);

    void RecordWallContact(Collision collision)
    {
        if (!airborne || fallen || controlLocked || wallBounceCooldownTimer > 0f) return;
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

                    if (onWall) return;      // już przyklejony – kierunek i odstęp prowadzi WallRide
                    if (!WallLargeEnough(n, 1f, out Vector3 fitted, out _)) continue;
                    n = fitted;
                    wallNormal = n;
                    wallApproachAngle = approachDeg;
                    wallContactTimer = wallCoyoteTime;
                    lastWallContact = Time.fixedTime;
                    Vector3 right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
                    wallSide = Vector3.Dot(n, right) >= 0f ? 1f : -1f;   // normalna w prawo = ściana po lewej
                    return;
                }
            }
        }
    }

    // ------------------------------------------------------------ jazda po ścianie (BMX wallride)

    Vector3 WallRayOrigin => rb.position + Vector3.up * 0.5f;

    /// <summary>Promień (albo kula, gdy radius > 0) do ściany z pominięciem własnych zderzaczy roweru.</summary>
    bool CastToWall(Vector3 origin, Vector3 dir, float dist, out RaycastHit best, float radius = 0f)
    {
        best = default;
        bool found = false;
        float nearest = float.MaxValue;
        int n = radius > 0f
            ? Physics.SphereCastNonAlloc(origin, radius, dir, wallHits, dist, ~0, QueryTriggerInteraction.Ignore)
            : Physics.RaycastNonAlloc(origin, dir, wallHits, dist, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var h = wallHits[i];
            if (h.collider.attachedRigidbody == rb || h.collider.transform.IsChildOf(transform)) continue;
            if (radius > 0f && h.distance <= 0f) continue;   // kula startowała już w czymś – brak sensownej normalnej
            if (h.distance < nearest) { nearest = h.distance; best = h; found = true; }
        }
        return found;
    }

    const int WallSamples = 6;
    readonly float[] probeAt = new float[WallSamples], probeDist = new float[WallSamples], probeWork = new float[WallSamples * WallSamples];
    readonly RaycastHit[] probeHit = new RaycastHit[WallSamples];
    float nextWallRejectLog;

    /// <summary>
    /// Bada ścianę kilkoma promieniami wzdłuż niej (od from do to metrów względem roweru) i dopasowuje do trafień prostą
    /// odporną na pojedyncze ozdoby i szpary. Zwraca ogólny kierunek ściany, odstęp od najbardziej wystającego miejsca,
    /// liczbę pasujących punktów oraz trafienie najbliższe roweru.
    /// </summary>
    int ProbeWall(Vector3 origin, Vector3 n, float from, float to, float reach,
                  out Vector3 normal, out float gap, out RaycastHit near, out float first, out float last)
    {
        const float Back = 0.3f;   // promienie startują trochę dalej od ściany, żeby wypukłość ich nie "połknęła"
        normal = n;
        gap = 0f;
        near = default;
        first = last = 0f;
        Vector3 tangent = Vector3.Cross(Vector3.up, n).normalized;
        if (Vector3.Dot(tangent, Quaternion.Euler(0f, yaw, 0f) * Vector3.forward) < 0f) tangent = -tangent;

        int count = 0;
        for (int i = 0; i < WallSamples; i++)
        {
            float at = Mathf.Lerp(from, to, i / (WallSamples - 1f));
            if (!CastToWall(origin + tangent * at + n * Back, -n, reach + Back, out var h) || Mathf.Abs(h.normal.y) > 0.35f) continue;
            probeAt[count] = at;
            probeDist[count] = h.distance - Back;
            probeHit[count] = h;
            count++;
        }
        if (count == 0) return 0;

        // Theil–Sen: mediana nachyleń par i mediana przesunięć.
        int pairs = 0;
        for (int i = 0; i < count; i++)
            for (int j = i + 1; j < count; j++)
                probeWork[pairs++] = (probeDist[j] - probeDist[i]) / (probeAt[j] - probeAt[i]);
        float slope = pairs > 0 ? Mathf.Clamp(Median(probeWork, pairs), -0.6f, 0.6f) : 0f;
        for (int i = 0; i < count; i++) probeWork[i] = probeDist[i] - slope * probeAt[i];
        float offset = Median(probeWork, count);

        int fitting = 0;
        float envelope = 0f, nearest = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            float residual = probeDist[i] - (offset + slope * probeAt[i]);
            if (Mathf.Abs(residual) > wallBumpTolerance) continue;
            if (fitting == 0) first = probeAt[i];
            last = probeAt[i];
            fitting++;
            envelope = Mathf.Min(envelope, residual);
            if (Mathf.Abs(probeAt[i]) < nearest) { nearest = Mathf.Abs(probeAt[i]); near = probeHit[i]; }
        }
        normal = (n + tangent * slope).normalized;
        gap = (offset + envelope) / Mathf.Sqrt(1f + slope * slope);
        return fitting;
    }

    static float Median(float[] values, int count)
    {
        System.Array.Sort(values, 0, count);
        return (values[(count - 1) / 2] + values[count / 2]) * 0.5f;
    }

    /// <summary>Czy od roweru do przodu jest dość ściany, żeby na niej wylądować (jedna szpara dozwolona).</summary>
    bool WallLargeEnough(Vector3 n, float distance, out Vector3 normal, out float gap)
    {
        int fitting = ProbeWall(WallRayOrigin, n, 0f, wallMinLength, distance + 0.8f, out normal, out gap, out _, out _, out float last);
        if (fitting >= WallSamples - 1 && last >= wallMinLength - 0.01f) return true;
        if (Time.time >= nextWallRejectLog)
        {
            nextWallRejectLog = Time.time + 0.5f;
            Logged?.Invoke($"wall_reject za mała ściana: punkty {fitting}/{WallSamples}, sięga {last:0.0} m");
        }
        return false;
    }

    /// <summary>
    /// Przyklejenie do ściany: od teraz rower prowadzimy sami po płaszczyźnie ściany (bez docisku siłami fizyki, więc bez drżenia).
    /// Pęd z lotu zostaje: kierunek wzdłuż ściany i nachylenie toru biorą się z prędkości w chwili wjazdu.
    /// </summary>
    void AttachToWall()
    {
        Vector3 n = wallNormal;
        // Ściana wagonu niesie jak dach: najpierw przechodzimy do jej układu, potem liczymy pęd.
        if (CastToWall(WallRayOrigin, -n, 2f, out var wallHit)) SetCarry(WallMotion(wallHit, out _));
        Vector3 v = LocalVelocity;
        Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        Vector3 tangent = Vector3.Cross(Vector3.up, n).normalized;
        if (Vector3.Dot(tangent, fwd) < 0f) tangent = -tangent;

        Vector3 inPlane = v - n * Vector3.Dot(v, n);
        float horiz = Mathf.Max(Vector3.Dot(inPlane, tangent), Mathf.Max(0f, speed) * Vector3.Dot(fwd, tangent));
        float vert = inPlane.y;
        wallAlong = tangent;
        wallSpeed = Mathf.Min(maxSpeed, Mathf.Sqrt(horiz * horiz + vert * vert));
        wallPitch = Mathf.Clamp(Mathf.Atan2(vert, Mathf.Max(0.01f, horiz)) * Mathf.Rad2Deg, -wallMaxPitch, wallMaxPitch);
        wallSlideFall = 0f;
        wallDistance = ProbeWall(WallRayOrigin, n, -0.4f, 1.6f, 2f, out _, out float wallGap, out _, out _, out _) > 0
            ? Mathf.Clamp(wallGap, 0.15f, 1f) : 0.4f;
        yaw = Mathf.Atan2(tangent.x, tangent.z) * Mathf.Rad2Deg;
        yawRate = 0f;
        onWall = true;
        airPush = Vector3.zero;
        pendingJumpVelY = 0f;
        wallContactTimer = wallCoyoteTime;
        rb.useGravity = false;
        // Wjazd w locie (zwykle bez pedałowania): przyczepność sprzed skoku trzyma się jeszcze przez okres łaski.
        lastPedalJudge = Mathf.Max(lastPedalJudge, Time.time);
        Logged?.Invoke($"wall_attach v={wallSpeed * 3.6f:0.0}km/h pitch={wallPitch:0}deg ang={wallApproachAngle:0}deg");
    }

    /// <summary>
    /// Krok jazdy po ścianie: kierownica w stronę ściany obraca tor w górę (kosztem pędu), od ściany – w dół (pęd rośnie).
    /// Im wolniej jedzie, tym szybciej opada (od wallHoldSpeed w górę – wcale). Puszcza: skok, koniec ściany, ziemia.
    /// </summary>
    void WallRide(float dt)
    {
        if (fallen || controlLocked) { DetachFromWall(false); return; }
        // Ziemia pod kołami (zsunięcie się na dół) kończy jazdę – normalne lądowanie przejmie następny krok.
        if (grounded && groundGap < hoverEnterHeight && rb.linearVelocity.y <= 0.1f) { DetachFromWall(false); return; }

        // Ściana obok? Jej brak (koniec ściany) zrzuca ze ściany z chwilą coyote na skok.
        int fitting = ProbeWall(WallRayOrigin, wallNormal, -0.4f, 1.6f, wallDistance + 0.6f,
                                out Vector3 fitted, out float wallGap, out var hit, out float firstAt, out float lastAt);
        if (fitting == 0 || firstAt > 0.5f || lastAt < 0f)   // ściana została cała z tyłu albo jej tu nie ma
        {
            DetachFromWall(true);
            Move(dt);
            return;
        }
        carry = WallMotion(hit, out float wallYawRate);
        Vector3 n = Quaternion.Euler(0f, wallYawRate * dt, 0f) * Vector3.RotateTowards(wallNormal, fitted, 4f * dt, 0f);
        n.y = 0f;
        n.Normalize();
        Vector3 tangent = Vector3.Cross(Vector3.up, n).normalized;
        if (Vector3.Dot(tangent, wallAlong) < 0f) tangent = -tangent;
        wallNormal = n;
        wallAlong = tangent;
        yaw = Mathf.Atan2(tangent.x, tangent.z) * Mathf.Rad2Deg;
        Vector3 right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
        wallSide = Vector3.Dot(n, right) >= 0f ? 1f : -1f;

        // Kierownica: w stronę ściany = w górę, od ściany = w dół; bez skrętu tor wraca do poziomu.
        float handlebar = steering != null ? steering.Angle : 0f;
        float climb = Mathf.Clamp(handlebar / 55f, -1f, 1f) * -wallSide;
        wallPitch = Mathf.MoveTowards(wallPitch, climb * wallMaxPitch, wallPitchRate * dt);

        // Pęd: pod górę zamienia się na wysokość, w dół wraca; do tego opór.
        float sinP = Mathf.Sin(wallPitch * Mathf.Deg2Rad);
        float cosP = Mathf.Cos(wallPitch * Mathf.Deg2Rad);
        // Pedałowanie napędza też na ścianie (ten sam napęd co na ziemi: tryb, jakość, zmęczenie), słabiej o wallDriveScale.
        float drive = pedals != null ? pedals.GetDriveAcceleration(wallSpeed) * wallDriveScale : 0f;
        float brake = Braking && wallSpeed > 0f ? brakeDeceleration : 0f;
        wallSpeed += (drive - brake - 9.81f * wallGravityScale * sinP - wallFriction - airDrag * wallSpeed * wallSpeed) * dt;
        wallSpeed = Mathf.Clamp(wallSpeed, 0f, maxSpeed);
        // Dash na ścianie: zryw wzdłuż toru (także pod górę), bez grawitacji i opadania.
        if (dashTimer > 0f) { wallSpeed = dashSpeed; wallSlideFall = 0f; }

        // Opadanie zależy od pędu: przy wallHoldSpeed i szybciej zero, wolniej rośnie z kwadratem braku prędkości.
        // Wygładzone (bez skoków przy błędzie pedałowania), więc kamera nie szarpie.
        float lack = 1f - Mathf.Clamp01(wallSpeed / Mathf.Max(0.1f, wallHoldSpeed));
        // Drugie źródło przyczepności: jakość pedałowania. Idealne pedałowanie = zero opadania przy każdej prędkości.
        float targetFall = wallSlideMaxSpeed * lack * lack * (1f - pedalGrip);
        wallSlideFall = Mathf.MoveTowards(wallSlideFall, targetFall, 9.81f * dt);

        Vector3 dir = tangent * cosP + Vector3.up * sinP;
        Vector3 v = dir * wallSpeed + Vector3.down * wallSlideFall;
        float gap = wallGap - wallDistance;                           // > 0 = za daleko od ściany
        v -= n * Mathf.Clamp(gap / dt * 0.5f, -3f, 3f);              // łagodne trzymanie stałego odstępu

        speed = wallSpeed;
        yawRate = 0f;
        gripLoad = 0f;
        sliding = false;
        climbing = wasClimbing = false;
        wallContactTimer = wallCoyoteTime;
        rb.useGravity = false;
        rb.MoveRotation(Quaternion.Euler(0f, yaw, 0f));
        rb.angularVelocity = Vector3.zero;
        rb.linearVelocity = ApplyTether(v + carry, dt);   // lina haka działa też podczas jazdy po ścianie
        lastForward = dir;

        if (jumpBufferTimer > 0f && jumpCooldownTimer <= 0f)
        {
            WallJump(dir * wallSpeed);
            Move(dt);
        }
    }

    /// <summary>Puszczenie ściany bez skoku: pęd poziomy przechodzi na model roweru w locie.</summary>
    void DetachFromWall(bool fromEdge)
    {
        Vector3 v = LocalVelocity;
        Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        speed = Mathf.Clamp(Vector3.Dot(new Vector3(v.x, 0f, v.z), fwd), 0f, maxSpeed);
        preWallSpeed = speed;
        onWall = false;
        wallContactTimer = fromEdge ? wallCoyoteTime : 0f;
        rb.useGravity = true;
        airborne = true;
        Logged?.Invoke($"wall_detach {(fromEdge ? "edge" : "ground")} v={speed * 3.6f:0.0}km/h");
    }

    /// <summary>
    /// Wall-jump (jak w BMX): wybicie z siłą zwykłego skoku wzdłuż osi, w której jest przechylony rower i kamera
    /// (gracz skacze tam, gdzie "patrzy góra" ekranu), plus pęd, który rower miał na ścianie.
    /// </summary>
    void WallJump(Vector3 along)
    {
        if (dashTimer > 0f) { EndDash(); along = along.normalized * Mathf.Min(along.magnitude, dashExitSpeed); }
        Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        Vector3 axis = Quaternion.AngleAxis(-lean, fwd) * Vector3.up;     // dodatni lean = przechył w prawo
        Vector3 push = new Vector3(axis.x, 0f, axis.z) * jumpSpeed;
        float away = Vector3.Dot(push, wallNormal);
        if (away < 0f) push -= wallNormal * away;                         // nigdy w głąb ściany
        Vector3 hAlong = new Vector3(along.x, 0f, along.z);
        float fwdPart = Vector3.Dot(hAlong, fwd);
        speed = Mathf.Clamp(fwdPart, 0f, maxSpeed);
        airPush = push + (hAlong - fwd * fwdPart);
        pendingJumpVelY = Mathf.Max(0.5f, axis.y * jumpSpeed + Mathf.Max(0f, along.y));
        onWall = false;
        wallContactTimer = 0f;
        wallBounceCooldownTimer = 0.15f;
        rb.useGravity = true;
        jumpBufferTimer = 0f;
        jumpCooldownTimer = jumpCooldown;
        jumpAirTimer = 0.12f;
        jumpPitch = jumpPitchKick;
        airJumpsLeft = maxAirJumps;
        climbing = false;
        wasClimbing = false;
        hovering = true;
        airborne = true;
        Logged?.Invoke($"wall_jump tilt={lean:0}deg up={pendingJumpVelY:0.0} side={push.magnitude:0.0} v={speed * 3.6f:0.0}km/h");
    }

    /// <summary>
    /// Asysta ściany (jak w Titanfall): przewiduje tor lotu na wallAssistHorizon s i sprawdza boki. Gdy ściana jest na torze
    /// pod dobrym kątem albo tuż obok, rower przechyla się już przed kontaktem, jest przyciągany poziomo (magnes) i z bliska
    /// przykleja się bez czekania na kolizję. Skręt od ściany wyłącza asystę.
    /// </summary>
    void WallAssist(float dt)
    {
        wallAhead = false;
        magnetVel = Vector3.zero;
        if (!airborne || fallen || controlLocked || onWall || wallBounceCooldownTimer > 0f || wallAssistHorizon <= 0f) return;

        Vector3 origin = WallRayOrigin;
        Vector3 v = LocalVelocity;
        Vector3 flatV = new Vector3(v.x, 0f, v.z);
        Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        Vector3 right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
        Vector3 flatDir = flatV.sqrMagnitude > 0.25f ? flatV.normalized : fwd;

        bool found = false;
        RaycastHit hit = default;
        float hitTime = 0f;

        // 1) Tor lotu: kilka odcinków paraboli sprawdzanych kulą.
        const int Steps = 6;
        float step = wallAssistHorizon / Steps;
        Vector3 p = origin, pv = v;
        for (int i = 0; i < Steps && !found; i++)
        {
            Vector3 next = p + pv * step + 0.5f * Physics.gravity * step * step;
            Vector3 seg = next - p;
            float len = seg.magnitude;
            if (len > 0.001f && CastToWall(p, seg / len, len, out var h, wallAssistRadius) && Mathf.Abs(h.normal.y) < 0.35f && AimedAt(h.normal, fwd))
            {
                hit = h;
                hitTime = i * step + step * (h.distance / len);
                found = true;
            }
            pv += Physics.gravity * step;
            p = next;
        }

        // 2) Boki: ściana równoległa do lotu (tor jej nie przecina).
        if (!found)
        {
            float best = float.MaxValue;
            for (int k = 0; k < 2; k++)
            {
                float s = k == 0 ? 1f : -1f;
                if (CastToWall(origin, right * s, wallSenseRange, out var h) && Mathf.Abs(h.normal.y) < 0.35f && h.distance < best
                    && AimedAt(h.normal, fwd))
                {
                    best = h.distance;
                    hit = h;
                    found = true;
                }
            }
            if (found) hitTime = wallAssistHorizon * Mathf.Clamp01(best / Mathf.Max(0.01f, wallSenseRange));
        }
        if (!found) return;

        Vector3 n = hit.normal;
        n.y = 0f;
        n.Normalize();
        float into = Mathf.Max(0f, -Vector3.Dot(flatDir, n));
        float angle = Mathf.Asin(Mathf.Clamp01(into)) * Mathf.Rad2Deg;
        if (angle > wallBounceMaxAngle) return;                      // czołowo w ścianę – zderzenie, nie wallrun

        float side = Vector3.Dot(n, right) >= 0f ? 1f : -1f;          // normalna w prawo = ściana po lewej
        // Skręt od ściany (ściana po lewej -> skręt w prawo) wyłącza asystę.
        float handlebar = steering != null ? steering.Angle : 0f;
        if (handlebar * side > wallAssistSteerRelease) return;

        float dist = Mathf.Max(0f, Vector3.Dot(origin - hit.point, n));
        if (!WallLargeEnough(n, dist, out Vector3 fittedNormal, out _)) return;
        n = fittedNormal;
        wallAhead = true;
        aheadNormal = n;
        aheadSide = side;
        aheadDistance = dist;
        aheadAngle = angle;
        aheadFactor = 1f - Mathf.Clamp01(hitTime / wallAssistHorizon);

        if (dist <= wallAttachDistance)
        {
            // Z bliska: przyklejenie od razu (jak Titanfall), bez czekania na kolizję.
            wallNormal = n;
            wallApproachAngle = angle;
            wallSide = side;
            lastWallContact = Time.fixedTime;
            AttachToWall();
            wallAhead = false;
            return;
        }
        if (dist < wallMagnetRange && wallMagnetSpeed > 0f)
            magnetVel = -n * wallMagnetSpeed * Mathf.Sqrt(Mathf.Clamp01(1f - dist / wallMagnetRange));
    }

    /// <summary>Czy przód roweru jest choć trochę skierowany w ścianę o tej normalnej (jazda równoległa nie wystarcza).</summary>
    bool AimedAt(Vector3 normal, Vector3 forward)
    {
        normal.y = 0f;
        return Vector3.Dot(forward, -normal.normalized) >= Mathf.Sin(wallAssistAimAngle * Mathf.Deg2Rad);
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        if (riderCollider != null) riderCollider.enabled = !fallen;   // leżący jeździec nie stoi nad rowerem
        if (jumpBufferTimer > 0f) jumpBufferTimer = Mathf.Max(0f, jumpBufferTimer - dt);
        if (jumpCooldownTimer > 0f) jumpCooldownTimer = Mathf.Max(0f, jumpCooldownTimer - dt);
        if (jumpAirTimer > 0f) jumpAirTimer = Mathf.Max(0f, jumpAirTimer - dt);
        if (wallContactTimer > 0f) wallContactTimer = Mathf.Max(0f, wallContactTimer - dt);
        if (wallBounceCooldownTimer > 0f) wallBounceCooldownTimer = Mathf.Max(0f, wallBounceCooldownTimer - dt);
        SampleGround();
        TrackSafePosition(dt);
        // Dash ładuje się czasem w locie i na ścianie (tylko w ruchu), także na haku.
        if (pedals != null)
            pedals.UpdateMovementCharge(dt, airborne && !onWall && !fallen, onWall && !fallen, LocalVelocity.magnitude);

        if (externalVelocity.HasValue && !fallen && !controlLocked)
        {
            // Hak przejmuje rower także ze ściany: puszczamy ścianę (bez coyote), żeby po odczepieniu nie wrócić do WallRide.
            if (onWall) { onWall = false; wallContactTimer = 0f; }
            wallAhead = false;
            magnetVel = Vector3.zero;
            liftWindow = 0f;
            groundTrack.Clear();
            if (dashTimer > 0f) EndDash();
            dashBufferTimer = 0f;
            MoveExternal(externalVelocity.Value);
            return;
        }
        if (!onWall) { UpdateCarry(dt); LimitCoasting(dt); }
        DecayPedalGrip(dt);
        UpdateDash(dt);

        // Przyklejenie do ściany: kontakt w locie (zapisany po poprzednim kroku fizyki) i nie zaraz po wall-jumpie.
        if (!onWall && airborne && !fallen && !controlLocked && wallBounceCooldownTimer <= 0f && Time.fixedTime - lastWallContact <= dt * 1.5f)
            AttachToWall();
        WallAssist(dt);
        if (onWall)
        {
            liftWindow = 0f;
            groundTrack.Clear();
            WallRide(dt);
            return;
        }

        Vector3 vel = LocalVelocity;
        float actual = Vector3.Dot(vel, lastForward);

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
                float room = Mathf.Max(0.01f, climbCeilingY - rb.position.y);
                sinPitch = Mathf.Min(sinPitch, room * stepClimbGain);
                // Szybko jadąc nie zadzieramy toru tak stromo (ale co najmniej 0,25, żeby nie wbić się w próg).
                float maxSin = Mathf.Max(0.25f, climbMaxUpSpeed / Mathf.Max(0.1f, Mathf.Abs(speed)));
                climbPitchSin = Mathf.Clamp(Mathf.Min(sinPitch, maxSin), 0.05f, 0.8f);
                climbing = true;
            }
        }

        float before = speed;
        bool wallGrace = airborne && (wallContactTimer > 0f || wallBounceCooldownTimer > 0f);
        if (!wallGrace && !dashStarted)
        {
            if (speed >= 0f) speed = Mathf.Min(speed, Mathf.Max(0f, actual) + 0.01f);
            else speed = Mathf.Max(speed, Mathf.Min(0f, actual) - 0.01f);
        }

        if (!fallen && !wallGrace && !dashStarted && before - speed > crashSpeedLoss)
            Fall(FallKind.Collision, 1f, $"uderzenie, utrata {(before - speed) * 3.6f:0} km/h", before);

        if (controlLocked && !fallen)
        {
            speed = Mathf.MoveTowards(speed, 0f, lockedBrakeDeceleration * dt);
            yawRate = 0f;
            gripLoad = 0f;
            Move(dt);
            return;
        }

        if (fallen)
        {
            speed = Mathf.MoveTowards(speed, 0f, slideDeceleration * dt);
            yawRate = 0f;
            gripLoad = 0f;
            Move(dt);
            return;
        }

        float drive = pedals != null ? pedals.GetDriveAcceleration(Mathf.Max(0f, speed)) : 0f;
        drive *= pedalPower * Mathf.InverseLerp(pedalTopSpeed, pedalFadeStart, speed);   // pedały nie rozpędzają powyżej pedalTopSpeed
        float brake = Braking ? brakeDeceleration : 0f;

        if (dashTimer > 0f)
        {
            speed = dashSpeed;   // dash nadpisuje napęd, opory i hamulec
        }
        else if (reverseHeld && speed <= reverseEngageSpeed && drive <= 0.01f)
        {
            speed = Mathf.Max(speed - reverseAcceleration * dt, -maxReverseSpeed);
        }
        else if (speed < 0f)
        {
            float pull = Mathf.Max(0f, -(drive + slopeAccel));
            float resist = brake + Mathf.Max(rollingResistance, reverseDrag - pull);
            speed = Mathf.Min(0f, speed + (drive + slopeAccel + resist) * dt);
            speed = Mathf.Max(speed, -maxRollBackSpeed);
        }
        else
        {
            float decel = rollingResistance + airDrag * speed * speed + brake + (sliding ? slideDrag : 0f);
            float next = speed + (drive - decel + slopeAccel) * dt;

            float pull = Mathf.Max(0f, -(drive + slopeAccel));
            if (next < 0f && pull > rollingResistance + brake + standstillHold)
                speed = Mathf.Max(next, -maxRollBackSpeed);
            else
                speed = Mathf.Clamp(next, 0f, maxSpeed);
        }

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
            onWall = false;
            airPush = Vector3.zero;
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

        if (jumpBufferTimer > 0f && airborne && wallContactTimer > 0f && wallBounceCooldownTimer <= 0f)
        {
            // Skok chwilę po zjechaniu z końca ściany (coyote): jak wall-jump, z bieżącym pędem.
            Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            WallJump(fwd * Mathf.Max(speed, preWallSpeed) + Vector3.up * Mathf.Max(0f, rb.linearVelocity.y));
        }
        else if (jumpBufferTimer > 0f && jumpCooldownTimer <= 0f)
        {
            bool groundJump = coyoteTimer > 0f;
            bool airJump = !groundJump && airJumpsLeft > 0;
            if (groundJump || airJump)
            {
                if (dashTimer > 0f) EndDash();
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

        hovering = jumpAirTimer > 0f || (!climbing && groundGap > (hovering ? hoverExitHeight : hoverEnterHeight));
        bool onGround = grounded && !hovering;
        // Dash w powietrzu leci prosto: bez grawitacji i bez opadania (skok w tym kroku ma pierwszeństwo).
        bool airDash = !onGround && dashTimer > 0f;
        rb.useGravity = !onGround && !airDash;
        Vector3 dir = onGround ? groundTangent : forward;
        if (climbing) dir = forward * Mathf.Sqrt(1f - climbPitchSin * climbPitchSin) + Vector3.up * climbPitchSin;
        Vector3 v = dir * speed;
        if (!onGround)
        {
            // Boczne odbicie od ściany: zostaje w locie i zanika powoli; na ścianie nie wciska w nią.
            airPush *= Mathf.Exp(-wallPushAirDrag * dt);
            v += airPush + magnetVel;
        }
        if (!onGround && wallContactTimer > 0f)
        {
            // Chwilę po zjechaniu z końca ściany nie wciskamy roweru z powrotem w jej płaszczyznę.
            float intoWall = Vector3.Dot(v, wallNormal);
            if (intoWall < 0f) v -= wallNormal * intoWall;
            float pushInto = Vector3.Dot(airPush, wallNormal);
            if (pushInto < 0f) airPush -= wallNormal * pushInto;
        }
        if (airDash && pendingJumpVelY <= 0f) v.y = 0f;
        if (pendingJumpVelY > 0f)
        {
            v.y = pendingJumpVelY;
            pendingJumpVelY = 0f;
        }
        else if (onGround && !climbing) v -= groundNormal * 0.3f;
        else if (!climbing)
        {
            v.y = rb.linearVelocity.y;
            if (wasClimbing && speed < rampLaunchSpeed) v.y = Mathf.Min(v.y, 0.3f);
        }
        v.y = LimitLift(v, onGround, dt);
        wasClimbing = climbing;
        rb.linearVelocity = ApplyTether(v + carry + slideOff, dt);
        lastForward = dir;
    }

    /// <summary>
    /// Po oderwaniu od ziemi (bez skoku) rower dostaje tylko tyle prędkości w górę, ile wynika z nachylenia terenu na
    /// ostatnich metrach: długa rampa wybija jak dotąd, a krawężnik czy wybój prawie wcale.
    /// </summary>
    float LimitLift(Vector3 v, bool onGround, float dt)
    {
        Vector3 moved = rb.position - trackLastPos - carry * dt;
        trackLastPos = rb.position;
        moved.y = 0f;
        float step = moved.magnitude;
        if (step > 3f) { groundTrack.Clear(); liftWindow = 0f; step = 0f; }   // restart, teleport, hak
        trackDistance += step;

        bool jumping = jumpAirTimer > 0f;
        if (jumping) { liftWindow = 0f; return v.y; }

        if (onGround || climbing)
        {
            groundTrack.Enqueue(new Vector2(trackDistance, groundRefY));
            while (groundTrack.Count > 1 && trackDistance - groundTrack.Peek().x > liftSlopeDistance) groundTrack.Dequeue();
            groundRise = groundRefY - groundTrack.Peek().y;
            liftWindow = 0.2f;
            return v.y;
        }

        if (liftWindow <= 0f) return v.y;
        liftWindow -= dt;
        float horizontal = new Vector2(v.x, v.z).magnitude;
        float allowed = Mathf.Max(minLiftSpeed, horizontal * Mathf.Max(0f, groundRise) / Mathf.Max(0.1f, liftSlopeDistance));
        if (v.y <= allowed) return v.y;
        if (v.y - allowed > 0.5f)
            Logged?.Invoke($"lift_cap up={v.y:0.0}->{allowed:0.0} wzniesienie={groundRise:0.00} v={speed * 3.6f:0.0}km/h");
        return allowed;
    }

    /// <summary>
    /// Narzuca rowerowi prędkość z zewnątrz (np. przyciąganie hakiem). Dopóki jest ustawiona (nie null), rower nie liczy
    /// własnego ruchu: nie napędza się, nie skręca, nie wykrywa zderzeń (gwałtowna zmiana kierunku nie kończy się
    /// upadkiem), a grawitacja jest wyłączona - Rigidbody porusza się dokładnie z tą prędkością. null oddaje sterowanie;
    /// rower jedzie dalej ze składową tej prędkości wzdłuż swojego kierunku. Ignorowane, gdy rower leży albo
    /// sterowanie jest zablokowane. Wywołuj z FixedUpdate (wartość działa od najbliższego kroku fizyki roweru).
    /// Opcjonalnie rower obraca się stopniowo (turnRate, stopnie/s) w stronę faceDirection (liczy się tylko jego
    /// rzut na poziom); turnRate = 0 albo kierunek pionowy/zerowy = bez obrotu.
    /// </summary>
    public void SetExternalVelocity(Vector3? velocity, Vector3 faceDirection = default, float turnRate = 0f)
    {
        externalVelocity = velocity;
        externalFacing = faceDirection;
        externalTurnRate = velocity.HasValue ? Mathf.Max(0f, turnRate) : 0f;
    }

    /// <summary>Czy rowerem steruje teraz prędkość z zewnątrz (<see cref="SetExternalVelocity"/>).</summary>
    public bool HasExternalVelocity => externalVelocity.HasValue;

    /// <summary>
    /// Uwięź (np. lina haka): od tej chwili rower nie oddali się od <paramref name="anchor"/> dalej niż
    /// <paramref name="length"/> (m) - składowa prędkości "od zaczepu" jest usuwana, gdy lina jest napięta, więc
    /// w powietrzu rower wisi i buja się jak wahadło, a na ziemi może jeździć tylko po okręgu lub w stronę zaczepu.
    /// Usunięta w ostatnim kroku prędkość jest dostępna w <see cref="TetherOutwardSpeed"/> (do zerwania liny przy
    /// szarpnięciu). null zdejmuje uwięź. Wywołuj z FixedUpdate co krok, jeśli zaczep się porusza.
    /// </summary>
    public void SetTether(Vector3? anchor, float length = 0f, Vector3 anchorVelocity = default)
    {
        tetherVelocity = anchor.HasValue ? anchorVelocity : Vector3.zero;
        tetherAnchor = anchor;
        tetherLength = Mathf.Max(0.01f, length);
        if (!anchor.HasValue) TetherOutwardSpeed = 0f;
    }

    /// <summary>Prędkość (m/s) "od zaczepu", którą uwięź zatrzymała w ostatnim kroku fizyki - siła szarpnięcia liny.</summary>
    public float TetherOutwardSpeed { get; private set; }

    Vector3 tetherVelocity;       // prędkość zaczepu (pociąg)
    const float TowAcceleration = 30f;    // m/s² – jak szybko napięta lina na pociągu nadaje swoją prędkość
    const float TowJerkLimit = 5f;        // m/s – tyle "od zaczepu" lina na pociągu zatrzymuje od razu

    bool TetherMoving => tetherAnchor.HasValue && tetherVelocity.sqrMagnitude > 1f;
    bool Towed => TetherMoving && Vector3.Distance(rb.position, tetherAnchor.Value) >= tetherLength - 0.1f;

    Vector3 ApplyTether(Vector3 v, float dt)
    {
        TetherOutwardSpeed = 0f;
        if (!tetherAnchor.HasValue) return v;

        Vector3 toAnchor = tetherAnchor.Value - rb.position;
        float dist = toAnchor.magnitude;
        if (dist < 1e-4f || dist < tetherLength - 0.01f) return v;   // lina luźna

        Vector3 dir = toAnchor / dist;
        float outward = -Vector3.Dot(v - tetherVelocity, dir);
        if (outward > 0f)
        {
            // Zaczep na pociągu: bez szarpnięcia – resztę prędkości rower przejmuje stopniowo (UpdateCarry).
            bool moving = TetherMoving;
            v += dir * (moving ? Mathf.Min(outward, TowJerkLimit) : outward);
            if (!moving) TetherOutwardSpeed = outward;
        }
        // Korekta, gdy rower już jest za daleko (np. po kolizji): łagodnie z powrotem na długość liny.
        float excess = dist - tetherLength;
        if (excess > 0f) v += dir * Mathf.Min(excess * 0.5f / dt, 5f);
        return v;
    }

    void MoveExternal(Vector3 v)
    {
        // Stopniowy obrót w stronę zadanego kierunku; yawRate = faktyczna prędkość obrotu, więc rower się w nim
        // naturalnie przechyla (jak w zakręcie).
        float dt = Time.fixedDeltaTime;
        yawRate = 0f;
        Vector3 face = new Vector3(externalFacing.x, 0f, externalFacing.z);
        if (externalTurnRate > 0f && face.sqrMagnitude > 1e-6f)
        {
            float targetYaw = Mathf.Atan2(face.x, face.z) * Mathf.Rad2Deg;
            float newYaw = Mathf.MoveTowardsAngle(yaw, targetYaw, externalTurnRate * dt);
            yawRate = Mathf.DeltaAngle(yaw, newYaw) * Mathf.Deg2Rad / dt;
            yaw = newYaw;
        }

        Quaternion rotation = Quaternion.Euler(0f, yaw, 0f);
        Vector3 forward = rotation * Vector3.forward;

        rb.MoveRotation(rotation);
        rb.angularVelocity = Vector3.zero;
        rb.useGravity = false;
        v = ApplyTether(v, dt);
        rb.linearVelocity = v;

        // Prędkość jazdy = składowa wzdłuż kierunku roweru: HUD/FOV pokazują ruch, a po oddaniu sterowania test
        // zderzeń (porównanie z faktyczną prędkością wzdłuż lastForward) nie widzi skoku i nie przewraca roweru.
        // Po puszczeniu przy pociągu pęd liczymy względem niego.
        carry = tetherVelocity;
        carrierCar = null;
        carryLocked = false;
        slideOff = Vector3.zero;
        speed = Mathf.Clamp(Vector3.Dot(v - carry, forward), 0f, maxSpeed);
        lastForward = forward;
        gripLoad = 0f;
        climbing = wasClimbing = false;
        pendingJumpVelY = 0f;
        airborne = !grounded;
        if (airborne) lastAirVelY = v.y;
    }

    /// <summary>
    /// Dash: pełny pasek daje jeden gwałtowny zryw w kierunku jazdy – na ziemi, w powietrzu i na ścianie.
    /// </summary>
    void UpdateDash(float dt)
    {
        dashStarted = false;
        if (dashTimer > 0f)
        {
            dashTimer -= dt;
            if (dashTimer <= 0f) EndDash();
        }
        if (dashBufferTimer <= 0f) return;
        dashBufferTimer -= dt;
        if (dashTimer > 0f || fallen || controlLocked || pedals == null || !pedals.TryUseDash()) return;

        dashBufferTimer = 0f;
        float current = Mathf.Max(0f, onWall ? wallSpeed : speed);
        dashSpeed = Mathf.Max(dashVelocity, current);
        dashExitSpeed = Mathf.Min(maxSpeed, current + dashExitBoost);
        dashTimer = dashTime;
        dashStarted = true;
        speed = dashSpeed;
        if (onWall) wallSpeed = dashSpeed;
        airPush = Vector3.zero;   // zryw idzie prosto tam, gdzie patrzymy
        Logged?.Invoke($"dash_start v={current * 3.6f:0.0}km/h {(onWall ? "wall" : airborne ? "air" : "ground")}");
    }

    void EndDash()
    {
        dashTimer = 0f;
        speed = Mathf.Min(speed, dashExitSpeed);
        wallSpeed = Mathf.Min(wallSpeed, dashExitSpeed);
    }

    void Fall(FallKind kind, float side, string description, float atSpeed)
    {
        if (kind != FallKind.Slip)
        {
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
        dashTimer = dashBufferTimer = 0f;
        jumpBufferTimer = jumpCooldownTimer = jumpAirTimer = coyoteTimer = 0f;
        wallContactTimer = wallBounceCooldownTimer = 0f;
        onWall = false;
        airPush = Vector3.zero;
        wallAhead = false;
        magnetVel = Vector3.zero;
        airJumpsLeft = 0;
        airborne = false;
        pendingJumpVelY = 0f;
        jumpPitch = landDip = lastAirVelY = preWallSpeed = 0f;
        fallText = description;

        // Upadek na pociągu: rower zsuwa się z dachu w stronę bliższej krawędzi.
        if (carrierCar != null)
        {
            Vector3 right = carrierCar.right;
            float off = Vector3.Dot(rb.position - carrierCar.position, right);
            if (Mathf.Abs(off) < 0.2f) off = Vector3.Dot(transform.right, right) * fallSide;
            slideOff = right * (off < 0f ? -fallSlideOffSpeed : fallSlideOffSpeed);
        }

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

    /// <summary>Przewraca rower z zewnętrznej przyczyny (np. postrzał); wstaje się jak po zwykłym upadku.</summary>
    public void KnockDown(string description)
    {
        if (!fallen && !controlLocked) Fall(FallKind.Shot, 1f, description, Speed);
    }

    void StandUp()
    {
        fallen = false;
        slideOff = Vector3.zero;
        standProgress = 0f;
        if (pedals != null) pedals.enabled = !controlLocked;
        if (steering != null) steering.enabled = !controlLocked;
        Logged?.Invoke($"stand_up lay={downTimer:0.0}s");
    }

    void Update()
    {
        if (Time.timeScale == 0f) return;
        float dt = Time.deltaTime;
        if (steering != null) steering.Speed = Mathf.Abs(speed);
        if (pedals != null) pedals.Speed = Mathf.Max(0f, speed);

        var kb = Keyboard.current;
        reverseHeld = !fallen && !controlLocked && GameSettings.IsPressed(kb, GameAction.Reverse);

        if (fallen)
        {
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
            Braking = GameSettings.IsPressed(kb, GameAction.Brake);
            if (GameSettings.WasPressed(kb, GameAction.Jump)) jumpBufferTimer = 0.12f;
            if (GameSettings.WasPressed(kb, GameAction.Dash)) dashBufferTimer = 0.12f;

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
            if (RestartRequested != null) RestartRequested.Invoke();
            else ResetBike();
        }

        float spin = speed / wheelRadius * Mathf.Rad2Deg * dt;
        for (int i = 0; i < spinningWheels.Length; i++)
            if (spinningWheels[i] != null) spinningWheels[i].Rotate(spin, 0f, 0f, Space.Self);

        if (!fallen)
        {
            float targetLean = Mathf.Atan(speed * yawRate / 9.81f) * Mathf.Rad2Deg;
            if (sliding) targetLean += slideSide * slideExtraLean;
            // Jazda po ścianie (i chwila coyote po oderwaniu): rower z kamerą przechyla się od ściany, płynnie (wygładzanie
            // poniżej), a po odbiciu wraca do pionu tym samym wygładzaniem.
            if (wallContactTimer > 0f || onWall) targetLean = wallSide * wallTiltAngle;
            // Asysta: przechył narasta już w podejściu – im bliżej kontaktu, tym bliżej pełnego przechyłu od ściany.
            else if (wallAhead) targetLean = Mathf.Lerp(targetLean, aheadSide * wallTiltAngle, aheadFactor);
            targetLean = Mathf.Clamp(targetLean, -(maxLean + slideExtraLean), maxLean + slideExtraLean);
            lean = Mathf.Lerp(lean, targetLean, 1f - Mathf.Exp(-leanSharpness * dt));
        }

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
        float slopeTarget = grounded && !fallen ? -Mathf.Asin(Mathf.Clamp(groundTangent.y, -1f, 1f)) * Mathf.Rad2Deg * 0.6f : 0f;
        slopePitch = Mathf.Lerp(slopePitch, slopeTarget, 1f - Mathf.Exp(-4f * dt));
        jumpPitch = Mathf.Lerp(jumpPitch, 0f, 1f - Mathf.Exp(-7f * dt));
        landDip = Mathf.Lerp(landDip, 0f, 1f - Mathf.Exp(-12f * dt));
        if (viewCamera != null && baseFov > 1f)
        {
            float targetFov = baseFov + (fallen ? 0f : speedFovBoost * Mathf.Clamp01(Speed / Mathf.Max(1f, fovMaxSpeed)));
            // Dash: szybkie, mocne poszerzenie pola widzenia, potem spokojny powrót.
            if (dashTimer > 0f && !fallen) targetFov += dashFovKick;
            viewCamera.fieldOfView = Mathf.Lerp(viewCamera.fieldOfView, targetFov, 1f - Mathf.Exp(-(dashTimer > 0f ? 18f : 5f) * dt));
        }
        // Jazda po ścianie: kamera lekko unosi się / opuszcza za torem jazdy (ujemny pitch = w górę).
        wallViewPitchSmooth = Mathf.Lerp(wallViewPitchSmooth, onWall ? wallPitch * wallViewPitch : 0f, 1f - Mathf.Exp(-6f * dt));
        float pitch = (fallKind == FallKind.Slip ? 0f : maxPitch * pitchAmt) + slopePitch + (fallen ? 0f : jumpPitch) - wallViewPitchSmooth;
        float tilt = Mathf.Lerp(lean, fallSide * fallRoll, rollAmt);

        if (leanPivot != null)
        {
            Quaternion q = Quaternion.Euler(pitch, 0f, -tilt);
            leanPivot.localRotation = q;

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
        externalVelocity = null;
        externalTurnRate = 0f;
        SetTether(null);
        speed = 0f;
        reverseHeld = false;
        dashTimer = dashBufferTimer = 0f;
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
        onWall = false;
        airPush = Vector3.zero;
        wallAhead = false;
        magnetVel = Vector3.zero;
        lastWallContact = -1f;
        airJumpsLeft = maxAirJumps;
        airborne = false;
        pendingJumpVelY = 0f;
        jumpPitch = landDip = lastAirVelY = preWallSpeed = 0f;
        if (viewCamera != null && baseFov > 1f) viewCamera.fieldOfView = baseFov;
        lastForward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        rb.position = startPosition;
        rb.rotation = Quaternion.Euler(0f, yaw, 0f);
        // Transform od razu, nie dopiero w kroku fizyki: restart misji czyta z niego punkt startu.
        transform.SetPositionAndRotation(startPosition, rb.rotation);
        rb.linearVelocity = Vector3.zero;
        ClearCarry();
        rb.angularVelocity = Vector3.zero;
        if (pedals != null) { pedals.enabled = !controlLocked; pedals.ResetState(); }
        if (steering != null) { steering.enabled = !controlLocked; steering.ResetSteering(); }
    }
}