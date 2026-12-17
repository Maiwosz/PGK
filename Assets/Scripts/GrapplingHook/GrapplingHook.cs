using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Hak z liną chwytany myszką i przypięty do roweru - zachowuje się jak <see cref="Gun"/>, poza samym strzałem.
/// - Bez chwytu hak wisi na uchwycie (GrapplingHookHoldPoint w GrapplingHookHolder na rowerze) i jedzie razem z rowerem.
/// - Przytrzymanie LPM na haku "łapie" go: hak przechodzi do układu ramy roweru (obiekt Visual - ten sam,
///   w którym siedzi kamera), więc jedzie razem z rowerem i nie zostaje w tyle podczas jazdy.
/// - Celowanie przyrządami: punkt celu to to, co jest pod kursorem (promień z kamery). Hak ustawia się tak,
///   że linia celownicza (szczerbinka -> muszka) leży dokładnie na tym promieniu, a kursor systemowy jest wtedy
///   ukryty (<see cref="hideCursorWhileAiming"/>).
/// - Kamera płynnie obraca się w stronę kursora: obrót zależy od odległości kursora od punktu odniesienia
///   (środek ekranu albo środek roweru), a nie od samego promienia, więc nie ma sprzężenia (kamera nie "ucieka").
/// - Po puszczeniu LPM hak wraca na uchwyt - natychmiast albo płynnie (<see cref="instantReturn"/>).
/// - Lina (tylko gdy hak jest trzymany):
///   * klik PPM wystrzeliwuje linę z wylotu w stronę punktu celu; leci z prędkością <see cref="ropeSpeed"/>
///     do <see cref="maxRopeLength"/> - jeśli w nic nie trafi, znika;
///   * gdy grot wbije się w ścianę/obiekt, przytrzymanie PPM przyciąga rower do punktu zaczepienia
///     tak długo, jak PPM jest trzymany (puszczenie PPM przerywa przyciąganie, lina zostaje),
///     a krótkie kliknięcie PPM (<see cref="clickMaxDuration"/>) zrywa linę;
///   * przyczepiona lina się nie wydłuża (rower nie odjedzie dalej niż jej długość, w powietrzu buja się jak
///     na wahadle), a szarpnięcie szybsze niż <see cref="ropeBreakSpeed"/> ją zrywa;
///   * lina pęka też, gdy przetnie jakiś obiekt (brak bezpośredniej linii od wylotu do zaczepu);
///   * po dociągnięciu roweru do celu (<see cref="arriveDistance"/>) albo gdy rower utknie, lina znika;
///   * puszczenie haka (LPM) zrywa linę;
///   * sterowanie alternatywne (<see cref="holdToGrapple"/>): wciśnięcie PPM to strzał, trzymanie - lot grota
///     i automatyczne przyciąganie po wbiciu, puszczenie PPM zrywa linę.
/// Celowanie i lot liny działają w LateUpdate (po pochyleniu roweru i obrocie kierownicy - bez drgań),
/// a przyciąganie w FixedUpdate przez <see cref="BikeController.SetExternalVelocity"/> - PRZED BikeController
/// (DefaultExecutionOrder), żeby rower użył nowej prędkości w tym samym kroku fizyki.
/// </summary>
[DefaultExecutionOrder(-100)]
public class GrapplingHook : MonoBehaviour
{
    public enum State { Idle, Hover, Grabbed }
    public enum AimReference { ScreenCenter, BikeCenter }
    public enum RopeState { None, Flying, Attached }

    [SerializeField] Camera viewCamera;
    [Tooltip("Zasięg promienia do łapania haka (m).")]
    [SerializeField] float reachDistance = 10f;
    [Tooltip("Jak szybko hak dogania kursor i docelowy obrót (większe = sztywniej).")]
    [SerializeField] float followSharpness = 30f;

    [Header("Mocowanie na rowerze")]
    [Tooltip("Uchwyt, na którym wisi hak. Puste = obiekt 'GrapplingHookHoldPoint' (albo 'GrapplingHookHolder') w rowerze ze sceny.")]
    [SerializeField] Transform holder;
    [Tooltip("Układ roweru, względem którego liczona jest pozycja i obrót trzymanego haka. Puste = 'Visual' roweru (rama z kamerą).")]
    [SerializeField] Transform bikeFrame;

    [Header("Powrót po puszczeniu")]
    [Tooltip("Zaznaczone = hak od razu wraca na uchwyt; odznaczone = płynna animacja.")]
    [SerializeField] bool instantReturn = false;
    [Tooltip("Czas (s) płynnego powrotu na uchwyt.")]
    [SerializeField] float returnTime = 0.3f;

    [Header("Celowanie (podczas trzymania)")]
    [Tooltip("Od czego liczona jest odległość kursora przy obrocie kamery: od środka ekranu albo od środka roweru na ekranie.")]
    [SerializeField] AimReference aimReference = AimReference.ScreenCenter;
    [Tooltip("Punkt 'środka roweru' dla trybu BikeCenter. Puste = kierownica roweru.")]
    [SerializeField] Transform bikeCenter;
    [Tooltip("Wychylenie celowania w poziomie (stopnie) przy kursorze na lewej/prawej krawędzi ekranu; kamera obraca się o część tego kąta.")]
    [SerializeField, Range(0f, 360f)] float maxYaw = 45f;
    [Tooltip("Wychylenie celowania w pionie (stopnie) przy kursorze na górnej/dolnej krawędzi ekranu; kamera obraca się o część tego kąta.")]
    [SerializeField, Range(0f, 360f)] float maxPitch = 30f;
    [Tooltip("Punkt na linii celowniczej przy szczerbince (oś Z haka = kierunek linii celowniczej). Puste = obiekt 'SightRear' (albo środek haka).")]
    [SerializeField] Transform sightRear;
    [Tooltip("W jakiej odległości od kamery (m) trzymana jest szczerbinka - im bliżej, tym większy hak na ekranie.")]
    [SerializeField, Min(0.1f)] float holdDistance = 0.55f;
    [Tooltip("Zasięg wyszukiwania celu pod kursorem (m); bez trafienia cel leży na promieniu w tej odległości.")]
    [SerializeField] float aimRange = 250f;
    [Tooltip("Ukrywa kursor systemowy podczas trzymania haka - celuje się wtedy muszką i szczerbinką.")]
    [SerializeField] bool hideCursorWhileAiming = true;

    [Header("Kamera podczas celowania")]
    [Tooltip("Czy kamera obraca się w stronę celowania, gdy gracz trzyma hak.")]
    [SerializeField] bool rotateCamera = true;
    [Tooltip("Jaką część wychylenia celowania przejmuje kamera (0 = wcale, 1 = całość).")]
    [SerializeField, Range(0f, 1f)] float cameraAimFactor = 0.6f;
    [Tooltip("Jak szybko kamera nadąża za celowaniem i wraca po puszczeniu haka (większe = szybciej).")]
    [SerializeField] float cameraSharpness = 8f;
    [Tooltip("Największy obrót kamery w poziomie (stopnie) niezależnie od wychylenia celowania.")]
    [SerializeField, Range(0f, 180f)] float maxCameraYaw = 60f;
    [Tooltip("Największy obrót kamery w pionie (stopnie) - chroni przed patrzeniem pionowo w górę/dół.")]
    [SerializeField, Range(0f, 85f)] float maxCameraPitch = 40f;
    [Tooltip("Obrót widoku w poziomie przy kursorze na samej krawędzi ekranu (jak przy rozglądaniu). Przy środku celuje się jak dotąd, " +
             "a im bliżej krawędzi, tym szybciej widok dochodzi do tego kąta.")]
    [SerializeField, Range(0f, 180f)] float edgeViewYaw = 160f;
    [Tooltip("To samo w pionie.")]
    [SerializeField, Range(0f, 89f)] float edgeViewPitch = 89f;

    [Header("Strzał")]
    [Tooltip("Wylot haka: pozycja = miejsce wylotu, oś Z = przód. Puste = obiekt 'Muzzle' (albo przód obiektu 'Slide'/'Nozzle').")]
    [SerializeField] Transform muzzle;
    [Tooltip("Najkrótszy odstęp (s) między strzałami - ogranicza szybkostrzelność przy szybkim klikaniu PPM. 0 = bez limitu.")]
    [SerializeField, Min(0f)] float fireInterval = 0.25f;

    [Header("Lina")]
    [Tooltip("Prędkość lotu grota (m/s).")]
    [SerializeField, Min(1f)] float ropeSpeed = 600f;
    [Tooltip("Największa długość liny (m): tyle grot leci, zanim zniknie.")]
    [SerializeField, Min(1f)] float maxRopeLength = 60f;
    [Tooltip("Przyczepiona lina się nie wydłuża; gdy rower szarpnie od zaczepu z prędkością (m/s) większą niż ta, lina pęka. " +
             "Powyżej ok. 5,5 m/s szarpnięcie może też przewrócić rower (traktuje je jak zderzenie).")]
    [SerializeField, Min(0f)] float ropeBreakSpeed = 5f;
    [Tooltip("Lina pęka, gdy przetnie jakiś obiekt (brak bezpośredniej linii do zaczepu). Przeszkody bliżej zaczepu niż tyle (m) są pomijane - grot wbity w narożnik nie zrywa liny.")]
    [SerializeField, Min(0f)] float ropeBlockTolerance = 0.2f;
    [Tooltip("Warstwy, w które może się wbić grot.")]
    [SerializeField] LayerMask grappleMask = ~0;
    [Tooltip("Czy grot może się wbić w pociąg (lokomotywę, wagony i to, co na nich jest). Odznaczone = grot odbija się od pociągu i lina znika.")]
    [SerializeField] bool grappleTrain = true;
    [Tooltip("O ile (m) lina zaczepiona o pociąg może się chwilowo rozciągnąć, zanim rower nabierze jego prędkości.")]
    [SerializeField, Min(2f)] float trainRopeSlack = 8f;
    [Tooltip("Po tylu sekundach od wbicia w pociąg lina pęka, chyba że właśnie przyciąga (bez holowania w nieskończoność).")]
    [SerializeField, Min(0f)] float trainHoldTime = 2f;
    [Tooltip("Zaznaczone = po wbiciu grota trzeba ponownie kliknąć PPM, żeby zacząć przyciąganie; odznaczone = wystarczy dalej trzymać PPM od strzału.")]
    [SerializeField] bool pullRequiresNewClick = true;
    [Tooltip("Sterowanie alternatywne: wciśnięcie PPM wystrzeliwuje linę, dalsze trzymanie - lot i po wbiciu grota automatyczne przyciąganie, " +
             "puszczenie PPM zrywa linę. Zaznaczone = pullRequiresNewClick i clickMaxDuration są pomijane.")]
    [SerializeField] bool holdToGrapple = false;
    [Tooltip("Przy wbitym grocie: wciśnięcie PPM puszczone przed upływem tylu sekund to kliknięcie - zrywa linę; dłuższe to trzymanie - przyciąga.")]
    [SerializeField, Min(0.01f)] float clickMaxDuration = 0.2f;

    [Header("Przyciąganie")]
    [Tooltip("Prędkość (m/s) dodawana przez hak do obecnej prędkości roweru, gdy stoi; maleje liniowo z prędkością.")]
    [SerializeField, Min(0f)] float pullBonus = 5f;
    [Tooltip("Od tej prędkości (m/s) hak nic nie dodaje, tylko utrzymuje pęd – samym hakiem nie da się jechać szybciej.")]
    [SerializeField, Min(0.1f)] float bonusFadeSpeed = 10f;
    [Tooltip("Największa prędkość (m/s, na pociągu względem wagonu), do jakiej hak może rozpędzić rower. Kto wjedzie szybciej, zachowuje swoją prędkość.")]
    [SerializeField, Min(0.1f)] float maxPullSpeed = 20f;
    [Tooltip("Najmniejsza prędkość przyciągania (m/s, względem wagonu) przy zaczepie o pociąg – żeby dało się wejść na dach.")]
    [SerializeField, Min(0f)] float trainMinPullSpeed = 8f;
    [Tooltip("Prędkość (m/s) powrotu kotwiczki: czas powrotu zależy od odległości; dopóki nie wróci, nie da się strzelić.")]
    [SerializeField, Min(1f)] float ropeReturnSpeed = 40f;
    [Tooltip("Najkrótszy czas powrotu (s), także z bliska.")]
    [SerializeField, Min(0f)] float minRetractTime = 0.25f;
    [Tooltip("Jak szybko hak rozpędza rower ponad prędkość, z jaką się wjechało (m/s^2), gdy lina jest pozioma - mniej = łagodniejsze rozpędzanie.")]
    [SerializeField, Min(3f)] float pullSpeedGain = 6f;
    [Tooltip("Prędkość (m/s) wciągania na pionowej linie - im bardziej lina jest pochylona, tym mniejszy ma wpływ.")]
    [SerializeField, Min(0f)] float liftPullSpeed = 10f;
    [Tooltip("Jak szybko hak rozpędza rower na pionowej linie (m/s^2); przy pochylonej - pomiędzy tą wartością a pullSpeedGain.")]
    [SerializeField, Min(3f)] float liftSpeedGain = 40f;
    [Tooltip("Jaka część grawitacji działa w powietrzu w poprzek liny podczas przyciągania: więcej = rower mocniej zwisa, 0 = leci prosto do zaczepu.")]
    [SerializeField, Range(0f, 1f)] float pullGravity = 0.5f;
    [Tooltip("Jak szybko wygasa ruch w poprzek liny (1/s): mniej = dłuższe bujanie, więcej = prostszy tor do zaczepu.")]
    [SerializeField, Min(0.1f)] float swingDamping = 3f;
    [Tooltip("Największe przyspieszenie (m/s^2), z jakim lina zmienia prędkość roweru wzdłuż siebie.")]
    [SerializeField, Min(0.1f)] float pullAcceleration = 150f;
    [Tooltip("Hamowanie przy celu: prędkość przyciągania nie przekracza odległości od celu razy ta wartość (1/s).")]
    [SerializeField, Min(0.1f)] float arrivalSlowdown = 4f;
    [Tooltip("Odległość (m) środka roweru od punktu zaczepienia, przy której rower jest uznany za dociągnięty - lina znika.")]
    [SerializeField, Min(0.1f)] float arriveDistance = 1.5f;
    [Tooltip("Jeśli podczas przyciągania rower przez tyle sekund nie zbliży się do celu (np. oparł się o ścianę pod zaczepem), lina znika.")]
    [SerializeField, Min(0.05f)] float stallTime = 0.2f;
    [Tooltip("Czy podczas przyciągania rower obraca się przodem w stronę zaczepu.")]
    [SerializeField] bool turnTowardAnchor = true;
    [Tooltip("Pozioma prędkość (m/s), od której rower zaczyna się obracać w stronę zaczepu.")]
    [SerializeField, Min(0f)] float turnMinSpeed = 3f;
    [Tooltip("Pozioma prędkość (m/s), przy której obrót osiąga pełną szybkość (turnRate); pomiędzy - płynne narastanie.")]
    [SerializeField, Min(0f)] float turnFullSpeed = 8f;
    [Tooltip("Największa szybkość obrotu roweru w stronę zaczepu (stopnie/s).")]
    [SerializeField, Min(0f)] float turnRate = 120f;

    [Header("Wygląd liny")]
    [Tooltip("Materiał liny. Puste = materiał z shaderem Sprites/Default.")]
    [SerializeField] Material ropeMaterial;
    [SerializeField, Min(0.001f)] float ropeWidth = 0.015f;
    [SerializeField] Color ropeColor = new Color(0.35f, 0.27f, 0.18f, 1f);
    [Tooltip("Rozmiar grota lecącego na końcu liny (m).")]
    [SerializeField, Min(0.005f)] float headSize = 0.035f;

    [Header("Podświetlenie")]
    [Tooltip("Kolor korpusu haka (wszystkie renderery poza przyrządami celowniczymi).")]
    [SerializeField] Color idleColor = new Color(0.08f, 0.08f, 0.08f);
    [SerializeField] Color hoverColor = new Color(1f, 0.85f, 0.2f);
    [SerializeField] Color grabbedColor = new Color(0.25f, 0.95f, 0.35f);
    [Tooltip("Stały kolor muszki i szczerbinki (renderery z 'Sight' w nazwie), żeby były widoczne na tle celu.")]
    [SerializeField] Color sightColor = new Color(1f, 0.45f, 0.1f);

    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int ColorId = Shader.PropertyToID("_Color");

    MaterialPropertyBlock block;
    State state = State.Idle;

    // Miejsce spoczynku: uchwyt na rowerze (lub - bez roweru - pozycja startowa w scenie).
    Transform homeParent;
    Vector3 homeLocalPos;
    Quaternion homeLocalRot;
    // Płynny powrót (w układzie uchwytu, więc powrót "dogania" jadący rower).
    bool returning;
    float returnT;
    Vector3 returnFromPos;
    Quaternion returnFromRot;
    // Kamera: obrót spoczynkowy (lokalny) i bieżące, wygładzone wychylenie (stopnie: x = poziom, y = pion).
    Transform camTf;
    Quaternion camRestLocal;
    Vector2 camAim;

    Transform muzzleRef;
    Vector3 muzzleLocal;
    // Punkt szczerbinki w układzie haka (linia celownicza biegnie od niego wzdłuż osi Z haka).
    Vector3 sightLocal;
    Renderer[] renderers;
    Collider[] ownColliders;
    // Collidery pomijane przy szukaniu celu (własne + roweru).
    Collider[] aimIgnore;
    bool cursorHidden;
    // Czas (Time.time), od którego wolno oddać kolejny strzał.
    float nextFireTime;
    readonly RaycastHit[] hits = new RaycastHit[16];

    // Rower, którego Rigidbody jest przyciągane.
    BikeController bike;
    Rigidbody bikeBody;

    // Lina: stan, lecący grot i punkt zaczepienia (lokalnie w trafionym obiekcie, żeby nadążał za ruchomym celem).
    RopeState rope = RopeState.None;
    Vector3 headPos;
    Vector3 headDir;
    float headTravelled;
    Transform anchorTransform;
    Vector3 anchorLocal;
    Rigidbody anchorBody;         // ciało pod zaczepem (wagon = zaczep się porusza)
    Vector3 anchorWorld;
    // Bieżąca długość liny (m): ustalana przy wbiciu, potem tylko maleje.
    float ropeLength;
    float attachTime;
    // Przyciąganie: czy PPM po wbiciu grota został kliknięty (pullArmed) i jest trzymany (pullHeld - ustawiane
    // w LateUpdate, czytane w FixedUpdate), czy rower jest przyciągany i wykrywanie utknięcia.
    bool pullArmed;
    bool pullHeld;
    // Czas (Time.time) wciśnięcia PPM przy wbitym grocie - do odróżnienia kliknięcia (zerwanie) od trzymania.
    float pullPressTime = float.NegativeInfinity;
    bool pulling;
    float pullTargetSpeed;        // ustalana przy starcie przyciągania z prędkości, z jaką się jechało
    float pullSpeed;              // bieżąca: od prędkości wjazdu rośnie do pullTargetSpeed (patrz PullVelocity)
    // Powrót kotwiczki (cooldown): dopóki nie wróci, nie można strzelić.
    bool retracting;
    float retractProgress, retractDuration;
    Vector3 retractFrom;
    AudioSource readyAudio;
    AudioClip readyClip;
    float bestPullDistance;
    float stallTimer;

    // Wygląd liny: linia od wylotu do grota, grot na końcu i części modelu haka chowane, gdy grot jest wystrzelony.
    LineRenderer ropeLine;
    Transform ropeHead;
    Renderer[] hookParts;

    public State Current => state;
    public bool IsGrabbed => state == State.Grabbed;
    public RopeState Rope => rope;
    /// <summary>Czy rower jest właśnie przyciągany do punktu zaczepienia.</summary>
    public bool IsPulling => pulling;
    /// <summary>Punkt zaczepienia liny (świat); aktualny tylko przy <see cref="RopeState.Attached"/>.</summary>
    public Vector3 AnchorPoint => anchorWorld;
    /// <summary>Bieżące wychylenie celowania z położenia kursora (stopnie): x = poziom (+ w prawo), y = pion (+ w górę).</summary>
    public Vector2 AimAngles { get; private set; }
    /// <summary>Punkt celu pod kursorem (świat); aktualny tylko podczas trzymania haka.</summary>
    public Vector3 AimPoint { get; private set; }
    /// <summary>Pozycja wylotu haka w świecie.</summary>
    public Vector3 MuzzlePosition => muzzleRef != null ? muzzleRef.TransformPoint(muzzleLocal) : transform.position;

    void Awake()
    {
        homeParent = transform.parent;
        homeLocalPos = transform.localPosition;
        homeLocalRot = transform.localRotation;
        ownColliders = GetComponentsInChildren<Collider>(true);
        aimIgnore = ownColliders;
        renderers = GetComponentsInChildren<Renderer>(true);
        var parts = new List<Renderer>();
        foreach (var r in renderers)
            if (r.name.StartsWith("Hook")) parts.Add(r);
        hookParts = parts.ToArray();

        if (muzzle == null) muzzle = transform.Find("Muzzle");
        if (muzzle != null)
        {
            muzzleRef = muzzle;
            muzzleLocal = Vector3.zero;
        }
        else
        {
            // Bez wylotu w modelu: przednia ścianka zamka/lufy (sześcian o boku 1 w swoim układzie).
            Transform barrel = transform.Find("Slide");
            if (barrel == null) barrel = transform.Find("Nozzle");
            muzzleRef = barrel != null ? barrel : transform;
            muzzleLocal = barrel != null ? new Vector3(0f, 0f, 0.5f) : new Vector3(0f, 0f, 0.2f);
        }

        if (sightRear == null) sightRear = transform.Find("SightRear");
        sightLocal = sightRear != null ? transform.InverseTransformPoint(sightRear.position) : Vector3.zero;

        Apply();
    }

    void Start()
    {
        bike = FindFirstObjectByType<BikeController>();
        if (bike != null)
        {
            bikeBody = bike.GetComponent<Rigidbody>();
            if (holder == null) holder = FindDeep(bike.transform, "GrapplingHookHoldPoint");
            if (holder == null) holder = FindDeep(bike.transform, "GrapplingHookHolder");
            if (bikeFrame == null) bikeFrame = bike.transform.Find("Visual");
            if (bikeFrame == null) bikeFrame = bike.transform;
            if (bikeCenter == null)
            {
                var steering = bike.GetComponentInChildren<HandlebarSteering>();
                bikeCenter = steering != null ? steering.transform : bike.transform;
            }

            // Cel nie może leżeć na własnym rowerze.
            var ignore = new List<Collider>(ownColliders);
            ignore.AddRange(bike.GetComponentsInChildren<Collider>(true));
            aimIgnore = ignore.ToArray();
        }

        Camera cam = viewCamera != null ? viewCamera : Camera.main;
        if (cam != null)
        {
            camTf = cam.transform;
            camRestLocal = camTf.localRotation;
        }

        if (holder != null)
        {
            // Hak wisi pod rowerem (jego Rigidbody), więc jego collidery stają się wyzwalaczami - inaczej weszłyby
            // do złożonego collidera roweru i zmieniały jego fizykę. Łapanie myszką nadal działa (raycast uwzględnia wyzwalacze).
            foreach (var c in ownColliders) c.isTrigger = true;

            homeParent = holder;
            homeLocalPos = Vector3.zero;
            homeLocalRot = Quaternion.identity;
            transform.SetParent(holder, false);
            transform.SetLocalPositionAndRotation(homeLocalPos, homeLocalRot);
        }
    }

    void LateUpdate()
    {
        if (Time.timeScale == 0f) return;     // pauza (np. okno pomocy)
        var mouse = Mouse.current;
        Camera cam = viewCamera != null ? viewCamera : Camera.main;
        if (mouse == null || cam == null) return;

        Vector2 mousePos = mouse.position.ReadValue();

        // Najpierw obrót kamery (z położenia kursora na ekranie), potem promień myszy - żeby cel i hak liczyły się
        // już z nowym widokiem w tej samej klatce.
        bool holding = state == State.Grabbed && mouse.leftButton.isPressed;
        AimAngles = holding ? ComputeAim(cam, mousePos) : Vector2.zero;
        UpdateCamera(AimAngles);

        Ray ray = cam.ScreenPointToRay(mousePos);

        if (state != State.Grabbed)
        {
            bool under = IsUnderCursor(ray, out RaycastHit hit);
            SetState(under ? State.Hover : State.Idle);
            if (under && mouse.leftButton.wasPressedThisFrame)
                BeginGrab(hit);
        }
        else if (!mouse.leftButton.isPressed)
        {
            EndGrab();
        }
        else
        {
            AimPoint = FindAimPoint(ray);
            HoldOnSightLine(ray);
            if (holdToGrapple)
            {
                // Sterowanie alternatywne: wciśnięcie PPM = strzał, trzymanie = lot i (po wbiciu) przyciąganie,
                // puszczenie PPM = zerwanie liny na każdym etapie.
                if (mouse.rightButton.wasPressedThisFrame && rope == RopeState.None && !retracting && Time.time >= nextFireTime)
                {
                    nextFireTime = Time.time + fireInterval;
                    Fire();
                }
                else if (!mouse.rightButton.isPressed && rope != RopeState.None)
                {
                    BreakRope();
                }
                pullHeld = rope == RopeState.Attached && mouse.rightButton.isPressed;
            }
            // PPM tylko przy trzymanym haku: bez liny - strzał (jeden na kliknięcie, nie częściej niż fireInterval),
            // przy wbitym grocie - start przyciągania; w trakcie lotu grota kliknięcia są pomijane.
            else if (mouse.rightButton.wasPressedThisFrame)
            {
                if (rope == RopeState.Attached)
                {
                    pullArmed = true;
                    pullPressTime = Time.time;
                }
                else if (rope == RopeState.None && !retracting && Time.time >= nextFireTime)
                {
                    nextFireTime = Time.time + fireInterval;
                    Fire();
                }
            }
            // Przy wbitym grocie: krótki klik PPM (puszczony przed clickMaxDuration) zrywa linę,
            // dłuższe trzymanie przyciąga, a puszczenie po przytrzymaniu tylko przerywa przyciąganie.
            else if (mouse.rightButton.wasReleasedThisFrame && rope == RopeState.Attached && pullArmed
                     && Time.time - pullPressTime <= clickMaxDuration)
            {
                BreakRope();
            }
            if (!holdToGrapple)
                pullHeld = rope == RopeState.Attached && pullArmed && mouse.rightButton.isPressed;
        }

        if (rope == RopeState.Flying) UpdateFlight(Time.deltaTime);
        if (retracting) UpdateRetract(Time.deltaTime);
        UpdateRopeVisual();

        if (returning) UpdateReturn();
    }

    /// <summary>
    /// Przyciąganie roweru: co krok fizyki liczy prędkość w stronę zaczepu i przekazuje ją rowerowi
    /// (<see cref="BikeController.SetExternalVelocity"/>), który na ten czas wyłącza własny napęd, grawitację
    /// i wykrywanie zderzeń. Prędkość startuje od bieżącej prędkości Rigidbody (po kolizjach z poprzedniego kroku)
    /// i zmienia się płynnie (pullAcceleration). Puszczenie PPM albo koniec liny oddaje rowerowi sterowanie.
    /// </summary>
    void FixedUpdate()
    {
        if (rope != RopeState.Attached) return;
        if (bike == null || bikeBody == null || !RefreshAnchor() || (bike != null && (bike.Fallen || bike.ControlLocked)))
        {
            BreakRope();
            return;
        }

        Vector3 toAnchor = anchorWorld - bikeBody.position;
        float dist = toAnchor.magnitude;
        if (dist <= arriveDistance)
        {
            BreakRope();   // dociągnięty do celu - lina znika
            return;
        }

        // Szarpnięcie: rower w ostatnim kroku próbował odjechać od zaczepu szybciej niż ropeBreakSpeed - lina pęka.
        // Duża nadwyżka długości = rower został przeniesiony (reset, powrót po wypadnięciu z mapy) - też koniec liny.
        // Ruchomy zaczep (pociąg): lina nie pęka od szarpnięcia, tylko holuje – ma większy zapas długości.
        Vector3 anchorVelocity = AnchorVelocity(out bool moving);
        if (moving && !pullHeld && Time.time - attachTime > trainHoldTime)
        {
            BreakRope();
            return;
        }
        if (bike.TetherOutwardSpeed > ropeBreakSpeed || dist > ropeLength + (moving ? trainRopeSlack : 2f))
        {
            BreakRope();
            return;
        }

        // Lina przecina jakiś obiekt (brak bezpośredniej linii od wylotu do zaczepu) - lina pęka.
        if (RopeBlocked())
        {
            BreakRope();
            return;
        }

        // Lina nie wydłuża się: jej długość tylko maleje (zwijanie przy zbliżaniu się do zaczepu),
        // a rower nie może odjechać dalej niż ta długość.
        ropeLength = Mathf.Min(ropeLength, dist);
        bike.SetTether(anchorWorld, ropeLength, anchorVelocity);

        if (!pullHeld)
        {
            StopPull();   // PPM puszczony: lina wisi, rower jedzie sam
            return;
        }

        float dt = Time.fixedDeltaTime;
        if (!pulling)
        {
            pulling = true;
            bestPullDistance = dist;
            stallTimer = 0f;
            // Hak przenosi pęd i dodaje niewiele – tym mniej, im szybciej się już jedzie.
            float entry = (bikeBody.linearVelocity - anchorVelocity).magnitude;
            pullTargetSpeed = entry + pullBonus * Mathf.Clamp01(1f - entry / bonusFadeSpeed);
            if (moving) pullTargetSpeed = Mathf.Max(pullTargetSpeed, trainMinPullSpeed);
            // Kto jedzie szybciej, niż hak potrafi rozpędzić, zachowuje swoją prędkość - bez hamowania i przyspieszania.
            pullTargetSpeed = Mathf.Max(entry, Mathf.Min(pullTargetSpeed, maxPullSpeed));
            pullSpeed = entry;
        }

        Vector3 velocity = anchorVelocity + PullVelocity(bikeBody.linearVelocity - anchorVelocity, toAnchor / dist, dist, dt);

        // Obrót roweru w stronę zaczepu: dopiero od turnMinSpeed (poziomej), płynnie narastający do pełnego
        // turnRate przy turnFullSpeed - przy powolnym przyciąganiu rower się nie kręci w miejscu.
        float turn = 0f;
        if (turnTowardAnchor)
        {
            float horizontal = new Vector2(velocity.x, velocity.z).magnitude;
            turn = turnRate * Mathf.InverseLerp(turnMinSpeed, Mathf.Max(turnMinSpeed + 0.01f, turnFullSpeed), horizontal);
        }
        bike.SetExternalVelocity(velocity, toAnchor, turn);

        // Utknięcie (np. rower oparty o ścianę pod zaczepem): bez postępu przez stallTime - koniec liny.
        if (dist < bestPullDistance - 0.05f)
        {
            bestPullDistance = dist;
            stallTimer = 0f;
        }
        else if ((stallTimer += dt) >= stallTime)
        {
            BreakRope();
        }
    }

    /// <summary>
    /// Prędkość przyciągania (względem zaczepu) po jednym kroku. Lina ciągnie tylko wzdłuż siebie; w poprzek niej rower
    /// zachowuje pęd i zwisa pod własnym ciężarem, a ten ruch stopniowo wygasa i przechodzi w prędkość wzdłuż liny.
    /// Im bardziej stroma lina, tym szybciej wciąga.
    /// </summary>
    Vector3 PullVelocity(Vector3 v, Vector3 dir, float dist, float dt)
    {
        float steep = Mathf.Clamp01(dir.y);
        float target = Mathf.Max(pullTargetSpeed, Mathf.Min(liftPullSpeed * steep, maxPullSpeed));
        pullSpeed = Mathf.MoveTowards(pullSpeed, target, Mathf.Lerp(pullSpeedGain, liftSpeedGain, steep * steep) * dt);

        float along = Vector3.Dot(v, dir);
        Vector3 side = v - dir * along;
        // Na ziemi ciężar trzyma podłoże - zwis tylko w powietrzu.
        if (bike.Airborne) side += Vector3.ProjectOnPlane(Physics.gravity, dir) * (pullGravity * dt);
        side = Vector3.ClampMagnitude(side * Mathf.Exp(-swingDamping * dt), pullSpeed);

        // Łączna prędkość = pullSpeed: wzdłuż liny idzie to, czego nie zabiera ruch w poprzek.
        float alongTarget = Mathf.Sqrt(Mathf.Max(0f, pullSpeed * pullSpeed - side.sqrMagnitude));
        alongTarget = Mathf.Min(alongTarget, dist * arrivalSlowdown);
        along = Mathf.MoveTowards(along, alongTarget, pullAcceleration * dt);
        return dir * along + side;
    }

    void OnDisable()
    {
        BreakRope();
        retracting = false;
        UpdateRopeVisual();
        if (state == State.Grabbed) EndGrab();
        SetState(State.Idle);
        SetCursorHidden(false);
        // Nie zostawiamy obróconej kamery, gdy hak zostanie wyłączony.
        if (camTf != null && camAim != Vector2.zero) camTf.localRotation = camRestLocal;
        camAim = Vector2.zero;
    }

    public void SetState(State newState)
    {
        if (state == newState) return;
        state = newState;
        Apply();
    }

    bool IsUnderCursor(Ray ray, out RaycastHit best)
    {
        best = default;
        int count = Physics.RaycastNonAlloc(ray, hits, reachDistance, ~0, QueryTriggerInteraction.Collide);
        float bestDist = float.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            if (hits[i].distance >= bestDist) continue;
            if (hits[i].collider.GetComponentInParent<GrapplingHook>() != this) continue;
            best = hits[i];
            bestDist = hits[i].distance;
            found = true;
        }
        return found;
    }

    void BeginGrab(RaycastHit hit)
    {
        returning = false;
        // Trzymany hak żyje w układzie ramy roweru: jedzie razem z nim, a kierownica już go nie obraca.
        if (bikeFrame != null && transform.parent != bikeFrame) transform.SetParent(bikeFrame, true);
        AimPoint = hit.point;
        SetState(State.Grabbed);
        if (hideCursorWhileAiming) SetCursorHidden(true);
    }

    void EndGrab()
    {
        BreakRope();   // puszczenie haka zrywa linę
        SetState(State.Idle);
        SetCursorHidden(false);
        AimAngles = Vector2.zero;
        if (transform.parent != homeParent) transform.SetParent(homeParent, true);

        if (instantReturn || returnTime <= 0f)
        {
            returning = false;
            transform.SetLocalPositionAndRotation(homeLocalPos, homeLocalRot);
        }
        else
        {
            returning = true;
            returnT = 0f;
            returnFromPos = transform.localPosition;
            returnFromRot = transform.localRotation;
        }
    }

    /// <summary>
    /// Punkt celu: najbliższe trafienie promienia kamery przez kursor (z pominięciem haka, roweru i wyzwalaczy),
    /// a bez trafienia - punkt na promieniu w odległości <see cref="aimRange"/>.
    /// </summary>
    Vector3 FindAimPoint(Ray ray)
    {
        int count = Physics.RaycastNonAlloc(ray, hits, aimRange, ~0, QueryTriggerInteraction.Ignore);
        float best = aimRange;
        for (int i = 0; i < count; i++)
        {
            if (hits[i].distance >= best) continue;
            if (System.Array.IndexOf(aimIgnore, hits[i].collider) >= 0) continue;
            best = hits[i].distance;
        }
        return ray.GetPoint(best);
    }

    /// <summary>
    /// Ustawia hak tak, by linia celownicza (szczerbinka -> muszka, równoległa do osi Z haka) leżała na promieniu
    /// kamery przez kursor: szczerbinka w odległości <see cref="holdDistance"/> od kamery, przód w stronę celu.
    /// Wygładzanie odbywa się w układzie ramy roweru, więc ruch roweru przenosi się na hak od razu, bez opóźnienia.
    /// </summary>
    void HoldOnSightLine(Ray ray)
    {
        Vector3 up = bikeFrame != null ? bikeFrame.up : Vector3.up;
        if (Mathf.Abs(Vector3.Dot(ray.direction, up)) > 0.995f)
            up = bikeFrame != null ? bikeFrame.forward : Vector3.forward; // promień prawie pionowy - inna oś odniesienia
        Quaternion worldRot = Quaternion.LookRotation(ray.direction, up);
        Vector3 sightOffset = worldRot * Vector3.Scale(transform.lossyScale, sightLocal);
        Vector3 worldPos = ray.GetPoint(holdDistance) - sightOffset;

        Transform parent = transform.parent;
        Vector3 targetPos = parent != null ? parent.InverseTransformPoint(worldPos) : worldPos;
        Quaternion targetRot = parent != null ? Quaternion.Inverse(parent.rotation) * worldRot : worldRot;

        float k = 1f - Mathf.Exp(-followSharpness * Time.deltaTime);
        transform.SetLocalPositionAndRotation(
            Vector3.Lerp(transform.localPosition, targetPos, k),
            Quaternion.Slerp(transform.localRotation, targetRot, k));
    }

    void SetCursorHidden(bool hidden)
    {
        if (cursorHidden == hidden) return;
        cursorHidden = hidden;
        Cursor.visible = !hidden;
    }

    /// <summary>
    /// Wychylenie celowania (stopnie) z odległości kursora od punktu odniesienia: na środku 0, przy krawędzi ekranu
    /// <see cref="maxYaw"/> / <see cref="maxPitch"/>. Punkt "środka roweru" jest rzutowany przy kamerze w pozycji
    /// spoczynkowej - inaczej obrót kamery przesuwałby punkt odniesienia i nakręcał wychylenie.
    /// </summary>
    Vector2 ComputeAim(Camera cam, Vector2 mousePos)
    {
        Vector2 center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        if (aimReference == AimReference.BikeCenter && bikeCenter != null)
        {
            bool restore = camTf == cam.transform;
            Quaternion current = cam.transform.localRotation;
            if (restore) cam.transform.localRotation = camRestLocal;
            Vector3 sp = cam.WorldToScreenPoint(bikeCenter.position);
            if (restore) cam.transform.localRotation = current;
            if (sp.z > 0f) center = sp;
        }
        float nx = Mathf.Clamp((mousePos.x - center.x) / Mathf.Max(1f, Screen.width * 0.5f), -1f, 1f);
        float ny = Mathf.Clamp((mousePos.y - center.y) / Mathf.Max(1f, Screen.height * 0.5f), -1f, 1f);
        return new Vector2(nx * maxYaw, ny * maxPitch);
    }

    /// <summary>
    /// Obraca kamerę w stronę celowania o część wychylenia (<see cref="cameraAimFactor"/>, ograniczoną przez
    /// <see cref="maxCameraYaw"/> / <see cref="maxCameraPitch"/>), a po puszczeniu haka płynnie wraca do obrotu
    /// spoczynkowego. Zmieniany jest tylko lokalny obrót kamery - jej pozycję nadal ustawia rower.
    /// </summary>
    void UpdateCamera(Vector2 aim)
    {
        if (camTf == null) return;
        Vector2 target = rotateCamera ? aim * cameraAimFactor : Vector2.zero;
        if (rotateCamera)
        {
            target.x = ViewAngle(aim.x, maxYaw, maxCameraYaw, edgeViewYaw);
            target.y = ViewAngle(aim.y, maxPitch, maxCameraPitch, edgeViewPitch);
        }
        if (target == Vector2.zero && camAim == Vector2.zero) return;

        camAim = Vector2.Lerp(camAim, target, 1f - Mathf.Exp(-cameraSharpness * Time.deltaTime));
        if (target == Vector2.zero && camAim.sqrMagnitude < 1e-4f) camAim = Vector2.zero;

        Transform parent = camTf.parent;
        Quaternion parentRot = parent != null ? parent.rotation : Quaternion.identity;
        Vector3 up = bikeFrame != null ? bikeFrame.up : Vector3.up;
        Quaternion world = Quaternion.AngleAxis(camAim.x, up) * (parentRot * camRestLocal) * Quaternion.Euler(-camAim.y, 0f, 0f);
        camTf.localRotation = Quaternion.Inverse(parentRot) * world;
    }

    /// <summary>
    /// Kąt widoku z wychylenia celowania: liniowo jak dotąd (ułamek cameraAimFactor, do nearLimit) plus człon sześcienny,
    /// niezauważalny przy środku ekranu, który na krawędzi dopełnia do edge.
    /// </summary>
    float ViewAngle(float aim, float aimMax, float nearLimit, float edge)
    {
        float n = aimMax > 0f ? Mathf.Clamp(aim / aimMax, -1f, 1f) : 0f;
        float near = Mathf.Min(aimMax * cameraAimFactor, nearLimit);
        return n * near + n * n * n * Mathf.Max(0f, edge - near);
    }

    void UpdateReturn()
    {
        returnT += Time.deltaTime / returnTime;
        float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(returnT));
        transform.SetLocalPositionAndRotation(
            Vector3.Lerp(returnFromPos, homeLocalPos, t),
            Quaternion.Slerp(returnFromRot, homeLocalRot, t));
        if (returnT >= 1f) returning = false;
    }

    /// <summary>
    /// Wystrzał liny: grot wylatuje z wylotu w stronę punktu celu pod przyrządami (jak pocisk z broni).
    /// Gdy cel jest za wylotem albo tuż przy nim - wzdłuż osi haka. Lot i wbicie liczy <see cref="UpdateFlight"/>.
    /// </summary>
    void Fire()
    {
        Vector3 origin = MuzzlePosition;
        Vector3 forward = transform.forward;
        Vector3 dir = AimPoint - origin;
        if (dir.sqrMagnitude < 0.01f || Vector3.Dot(dir, forward) <= 0f) dir = forward;

        rope = RopeState.Flying;
        headPos = origin;
        headDir = dir.normalized;
        headTravelled = 0f;
        anchorTransform = null;
        pullArmed = false;
        pullHeld = false;
        pulling = false;
    }

    /// <summary>
    /// Lot grota: przesuwa go o odcinek i sprawdza promieniem, czy po drodze w coś trafił (z pominięciem haka,
    /// roweru i wyzwalaczy). Trafienie = wbicie (lina przechodzi w Attached); przekroczenie długości liny = lina znika.
    /// </summary>
    void UpdateFlight(float dt)
    {
        float step = Mathf.Min(ropeSpeed * dt, maxRopeLength - headTravelled);
        if (step <= 0f)
        {
            BreakRope();
            return;
        }

        if (RaycastRope(headPos, headDir, step, out RaycastHit hit))
        {
            // Pociąg (lokomotywa, wagony i to, co na nich jest) bez grappleTrain: grot się odbija - lina znika.
            if (!grappleTrain && hit.collider.GetComponentInParent<TrainController>() != null)
            {
                BreakRope();
                return;
            }

            rope = RopeState.Attached;
            attachTime = Time.time;
            headPos = hit.point;
            anchorTransform = hit.collider.transform;
            anchorBody = hit.collider.attachedRigidbody;
            anchorLocal = anchorTransform.InverseTransformPoint(hit.point);
            anchorWorld = hit.point;
            // Długość liny = odległość roweru od zaczepu w chwili wbicia (dalej już tylko maleje).
            ropeLength = bikeBody != null ? Vector3.Distance(bikeBody.position, hit.point) : headTravelled;
            // Bez wymogu nowego kliknięcia przyciąganie startuje od razu, jeśli PPM jest wciąż trzymany od strzału.
            pullArmed = !pullRequiresNewClick;
            // Trzymanie od strzału to nie kliknięcie: jego puszczenie nie zrywa liny.
            pullPressTime = float.NegativeInfinity;
            return;
        }

        headPos += headDir * step;
        headTravelled += step;
        if (headTravelled >= maxRopeLength - 1e-4f) BreakRope();
    }

    /// <summary>Pozioma prędkość zaczepu: niezerowa tylko na pociągu.</summary>
    Vector3 AnchorVelocity(out bool onTrain)
    {
        onTrain = false;
        if (trainController == null) trainController = FindFirstObjectByType<TrainController>();
        if (trainController == null || !trainController.TryGetPointMotion(anchorBody, anchorWorld, out Vector3 v, out _, out _)) return Vector3.zero;
        onTrain = true;
        return v;
    }

    TrainController trainController;

    bool RaycastRope(Vector3 origin, Vector3 dir, float distance, out RaycastHit best)
    {
        best = default;
        int count = Physics.RaycastNonAlloc(origin, dir, hits, distance, grappleMask, QueryTriggerInteraction.Ignore);
        float bestDist = float.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            if (hits[i].distance >= bestDist) continue;
            if (System.Array.IndexOf(aimIgnore, hits[i].collider) >= 0) continue;
            best = hits[i];
            bestDist = hits[i].distance;
            found = true;
        }
        return found;
    }

    /// <summary>
    /// Czy coś stoi na linii od wylotu do punktu zaczepienia (z pominięciem haka, roweru i wyzwalaczy).
    /// Trafienia tuż przy zaczepie (<see cref="ropeBlockTolerance"/>) się nie liczą - inaczej lina zrywałaby się
    /// o powierzchnię, w którą wbity jest grot, albo sąsiednią ściankę w narożniku. Obiekt zaczepu w innym miejscu
    /// (np. róg tego samego budynku albo jednej siatki mapy) normalnie zrywa linę.
    /// </summary>
    bool RopeBlocked()
    {
        Vector3 start = MuzzlePosition;
        Vector3 toAnchor = anchorWorld - start;
        float length = toAnchor.magnitude - ropeBlockTolerance;
        if (length <= 0f) return false;

        int count = Physics.RaycastNonAlloc(start, toAnchor.normalized, hits, length, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (System.Array.IndexOf(aimIgnore, hits[i].collider) >= 0) continue;
            return true;
        }
        return false;
    }

    /// <summary>Aktualizuje punkt zaczepienia (podąża za ruchomym obiektem); false, gdy obiekt zniknął.</summary>
    bool RefreshAnchor()
    {
        if (anchorTransform == null) return false;
        anchorWorld = anchorTransform.TransformPoint(anchorLocal);
        return true;
    }

    /// <summary>Usuwa linę (zerwanie, dociągnięcie albo chybienie) i oddaje rowerowi sterowanie prędkością.</summary>
    void BreakRope()
    {
        if (rope != RopeState.None)
        {
            retracting = true;
            retractProgress = 0f;
            retractFrom = headPos;
            retractDuration = Mathf.Max(minRetractTime, Vector3.Distance(headPos, MuzzlePosition) / ropeReturnSpeed);
        }
        rope = RopeState.None;
        anchorTransform = null;
        pullArmed = false;
        pullHeld = false;
        StopPull();
        if (bike != null) bike.SetTether(null);
        UpdateRopeVisual();
    }

    /// <summary>Kotwiczka wraca do wylotu ze stałą prędkością, od razu po zerwaniu; po dotarciu klik i hak jest znów gotowy.</summary>
    void UpdateRetract(float dt)
    {
        retractProgress += dt / Mathf.Max(0.01f, retractDuration);
        if (retractProgress < 1f)
        {
            headPos = Vector3.Lerp(retractFrom, MuzzlePosition, retractProgress);
            return;
        }
        retracting = false;
        if (readyAudio == null)
        {
            readyAudio = gameObject.AddComponent<AudioSource>();
            readyAudio.spatialBlend = 0f;
            readyAudio.playOnAwake = false;
            readyClip = ProcAudio.Tick(0.05f);
        }
        readyAudio.PlayOneShot(readyClip, GameSettings.EffectsGain);
    }

    /// <summary>Kończy przyciąganie i oddaje rowerowi sterowanie prędkością.</summary>
    void StopPull()
    {
        if (pulling && bike != null) bike.SetExternalVelocity(null);
        pulling = false;
    }

    /// <summary>Rysuje linę od wylotu do grota i chowa grot z modelu, gdy jest wystrzelony.</summary>
    void UpdateRopeVisual()
    {
        bool visible = rope != RopeState.None || retracting;
        if (hookParts != null)
            foreach (var r in hookParts)
                if (r != null) r.enabled = !visible;

        if (!visible)
        {
            if (ropeLine != null) ropeLine.enabled = false;
            if (ropeHead != null) ropeHead.gameObject.SetActive(false);
            return;
        }

        EnsureRopeVisual();
        if (rope == RopeState.Attached && RefreshAnchor()) headPos = anchorWorld;

        Vector3 start = MuzzlePosition;
        ropeLine.enabled = true;
        ropeLine.SetPosition(0, start);
        ropeLine.SetPosition(1, headPos);

        ropeHead.gameObject.SetActive(true);
        Vector3 along = headPos - start;
        ropeHead.SetPositionAndRotation(headPos,
            along.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(along) : Quaternion.LookRotation(headDir));
    }

    static Material defaultRopeMaterial;

    void EnsureRopeVisual()
    {
        if (ropeLine == null)
        {
            var go = new GameObject("GrapplingRope");
            ropeLine = go.AddComponent<LineRenderer>();
            ropeLine.useWorldSpace = true;
            ropeLine.positionCount = 2;
            ropeLine.widthMultiplier = ropeWidth;
            ropeLine.startColor = ropeLine.endColor = ropeColor;
            ropeLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ropeLine.receiveShadows = false;
            if (ropeMaterial != null) ropeLine.sharedMaterial = ropeMaterial;
            else
            {
                if (defaultRopeMaterial == null)
                    defaultRopeMaterial = new Material(Shader.Find("Sprites/Default")) { name = "GrapplingRope (runtime)" };
                ropeLine.sharedMaterial = defaultRopeMaterial;
            }
        }

        if (ropeHead == null)
        {
            var head = GameObject.CreatePrimitive(PrimitiveType.Cube);
            head.name = "GrapplingRopeHead";
            // Od razu (nie Destroy) - inaczej promień lotu mógłby w tej samej klatce trafić we własny grot.
            DestroyImmediate(head.GetComponent<Collider>());
            head.transform.localScale = new Vector3(headSize, headSize, headSize * 1.6f);
            var r = head.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            block ??= new MaterialPropertyBlock();
            r.GetPropertyBlock(block);
            block.SetColor(BaseColorId, idleColor);
            block.SetColor(ColorId, idleColor);
            r.SetPropertyBlock(block);
            ropeHead = head.transform;
        }
    }

    void OnDestroy()
    {
        if (ropeLine != null) Destroy(ropeLine.gameObject);
        if (ropeHead != null) Destroy(ropeHead.gameObject);
    }

    static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindDeep(root.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>
    /// Koloruje model haka wg stanu: najechanie podświetla cały hak, a trzymanie tylko chwyt ('Grip').
    /// Muszka i szczerbinka (nazwa z 'Sight') mają stały kolor.
    /// </summary>
    void Apply()
    {
        if (renderers == null) return;
        block ??= new MaterialPropertyBlock();

        foreach (var r in renderers)
        {
            if (r == null) continue;
            Color c;
            if (r.name.Contains("Sight")) c = sightColor;
            else if (state == State.Hover) c = hoverColor;
            else if (state == State.Grabbed && r.name == "Grip") c = grabbedColor;
            else c = idleColor;
            r.GetPropertyBlock(block);
            block.SetColor(BaseColorId, c);
            block.SetColor(ColorId, c);
            r.SetPropertyBlock(block);
        }
    }
}
