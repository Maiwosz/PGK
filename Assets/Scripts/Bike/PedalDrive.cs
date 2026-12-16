using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Rdzeń pedałowania na obiekcie roweru (wspólny dla wszystkich trybów sterowania):
///  - biegi: 3 x 7 kombinacji ustawionych w jednej kolejności od najlżejszej do najcięższej, wydajność biegu przy prędkości,
///  - model napędu: moment na korbie maleje z kadencją, siła = moment / (przełożenie * promień koła),
///  - wytrzymałość (stamina), pasek dasha ładowany jazdą/skokami, wybieg napędu po skoku, obrót korby i pedałów,
///  - wspólny stan skoku (noga, postęp, siła), który zapisuje aktywny tryb.
/// </summary>
public class PedalDrive : MonoBehaviour
{
    public enum Foot { None, Left, Right }

    /// <summary>Ocena kliknięcia. Start = pierwszy klik (rower stoi albo seria się zerwała); Early/Late = poza oknem łaski.</summary>
    public enum Judgement { None, Start, Perfect, Good, Early, Late, Mash, WrongFoot }

    [Header("Tryb sterowania")]
    [Tooltip("Aktywny tryb pedałowania: przeciągnij tu komponent trybu z tego samego obiektu (RhythmPedaling albo HoldPedaling).")]
    [SerializeField] PedalingMode mode;

    [Header("Biegi (kombinacje tarcza x zębatka w jednej kolejności od najlżejszej do najcięższej)")]
    [Tooltip("Liczba zębów tarcz z przodu.")]
    [SerializeField] int[] chainrings = { 28, 38, 48 };
    [Tooltip("Liczba zębów zębatek kasety z tyłu.")]
    [SerializeField] int[] cogs = { 32, 28, 24, 21, 18, 16, 14 };
    [Tooltip("Ile biegów ma gracz: z 21 kombinacji wybieramy tyle, rozłożonych równomiernie (geometrycznie) na pełnym zakresie przełożeń, od najlżejszej do najcięższej kombinacji.")]
    [SerializeField, Range(2, 21)] int gearCount = 7;
    [Tooltip("Rower startuje (i wstaje po upadku) na biegu optymalnym dla tej prędkości (m/s) – typowej dla ruszania. " +
             "Ta sama prędkość służy pasku biegów na postoju, żeby optimum było widać od startu.")]
    [SerializeField, Range(1.5f, 8f)] float startOptimumSpeed = 3f;

    [Header("Rowerzysta")]
    [SerializeField] float wheelRadius = 0.34f;
    [SerializeField] float totalMass = 85f;
    [Tooltip("Maksymalny moment na korbie (Nm) przy kadencji bliskiej zeru.")]
    [SerializeField] float peakTorque = 85f;
    [Tooltip("Prędkość kątowa korby (rad/s), przy której moment spada do zera.")]
    [SerializeField] float maxCrankOmega = 18f;
    [SerializeField] float drivetrainEfficiency = 0.97f;
    [Tooltip("Dolna granica prędkości używana do obliczeń przy ruszaniu (m/s).")]
    [SerializeField] float minEffectiveSpeed = 1.5f;
    [Tooltip("Minimalny czas trwania skoku (s).")]
    [SerializeField] float minStrokeTime = 0.07f;
    [Tooltip("Maksymalny czas trwania skoku (s).")]
    [SerializeField] float maxStrokeTime = 1.6f;

    [Header("Optimum biegu")]
    [Tooltip("Wydajność (ułamek szczytowej mocy przy danej kadencji), od której bieg uznajemy za optymalny (zielony na pasku biegów). " +
             "Bieg nie wpływa na zmęczenie, tylko na moc napędu.")]
    [SerializeField, Range(0.5f, 0.99f)] float sweetPowerFraction = 0.88f;

    [Header("Wytrzymałość (stamina) – zależy tylko od jakości pedałowania")]
    [Tooltip("Regeneracja na sekundę podczas serii dobrych trafień.")]
    [SerializeField] float staminaRegen = 0.05f;
    [Tooltip("Ile kolejnych dobrych trafień trzeba, żeby zaczęła się regeneracja.")]
    [SerializeField] int regenStreak = 3;
    [Tooltip("Regeneracja na sekundę, gdy nie pedałujesz (koasting, postój).")]
    [SerializeField] float staminaCoastRegen = 0.03f;
    [Tooltip("Poniżej tego poziomu stamina zaczyna spowalniać pedałowanie.")]
    [SerializeField, Range(0.05f, 1f)] float penaltyStartStamina = 0.5f;
    [Tooltip("Mnożnik szybkości pedałowania (i siły) przy pustej staminie.")]
    [SerializeField, Range(0.1f, 1f)] float minPedalSpeedFactor = 0.35f;

    [Header("Dash (ładowanie jazdą, lotem i jazdą po ścianie)")]
    [Tooltip("Ile paska (0..1) wpada na sekundę dobrego pedałowania (gdy seria trwa i napęd działa).")]
    [SerializeField] float dashGainPerSecGoodPedaling = 0.09f;
    [Tooltip("Dodatkowy pasek (0..1) za trafienie Perfect.")]
    [SerializeField] float dashGainPerfectHit = 0.04f;
    [Tooltip("Dodatkowy pasek (0..1) za trafienie Good / Start.")]
    [SerializeField] float dashGainGoodHit = 0.02f;
    [Tooltip("Pasek (0..1) za czyste lądowanie na zjeździe.")]
    [SerializeField] float dashGainDownhillLand = 0.16f;
    [Tooltip("Ładowanie czasem w powietrzu i na ścianie: przez tyle sekund ciągłego ruchu w danym stanie nie przybywa nic.")]
    [SerializeField] float dashMoveDelay = 0.4f;
    [Tooltip("Po opóźnieniu tempo ładowania rośnie z kwadratem czasu do maksimum po tylu sekundach.")]
    [SerializeField] float dashMoveRamp = 1.5f;
    [Tooltip("Największe tempo ładowania (pasek/s) w locie.")]
    [SerializeField] float dashAirMaxRate = 0.25f;
    [Tooltip("Największe tempo ładowania (pasek/s) podczas jazdy po ścianie.")]
    [SerializeField] float dashWallMaxRate = 0.35f;
    [Tooltip("Czas liczy się tylko, gdy rower porusza się szybciej niż tyle (m/s); wiszenie bez ruchu nie ładuje paska.")]
    [SerializeField] float dashMoveMinSpeed = 3f;

    [Header("Płynność napędu")]
    [Tooltip("Wybieg napędu: po ukończonym skoku napęd nie urywa się, tylko zanika w tym czasie (s). 0 = wyłączony.")]
    [SerializeField] float tailTime = 0.10f;
    [Tooltip("Poziom wybiegu po ukończonym skoku (profil siły: średnia skoku = 1, szczyt ok. 1,57), mnożony przez jakość skoku.")]
    [SerializeField] float tailFloor = 0.5f;

    [Header("Wizualizacja korby")]
    [Tooltip("Obiekt korby obracany razem ze skokiem (tylko wizualizacja; logika siedzi na rowerze).")]
    [SerializeField] Transform crank;
    [SerializeField] float crankFollowSpeed = 1500f;
    [SerializeField] Transform leftPedal;
    [SerializeField] Transform rightPedal;

    // ---- wspólny stan skoku (zapisuje go aktywny tryb)
    float crankBase;               // kąt korby (stopnie) na początku bieżącego skoku
    float angle;
    float tailLevel;               // poziom wybiegu napędu (w jednostkach profilu siły), zanika wykładniczo
    float stamina = 1f;
    float dashCharge;              // 0..1 (startuje na 0, ładuje się jazdą i skokami)
    float lastEffortTime = float.NegativeInfinity;
    int frontIndex;
    int rearIndex;
    int[] order;                   // kombinacje biegów (tarcza * 100 + zębatka) posortowane od najlżejszej do najcięższej
    int gearPos;
    PedalingMode appliedMode;
    BikeController hookedBike;

    /// <summary>Naładowanie dasha 0..1.</summary>
    public float DashCharge => dashCharge;
    public bool DashReady => dashCharge >= 0.999f;

    /// <summary>Ładuje pasek dasha (0..1) i loguje zdarzenie.</summary>
    public void AddDashCharge(float amount, string reason = null)
    {
        if (amount <= 0f) return;
        float before = dashCharge;
        dashCharge = Mathf.Clamp01(dashCharge + amount);
        if (!string.IsNullOrEmpty(reason) && dashCharge > before + 0.0005f)
            Log($"dash+{dashCharge - before:0.00} ({reason}) -> {dashCharge * 100f:0}%");
    }

    float airMoveTime;
    float wallMoveTime;

    float MoveRate(float t, float maxRate)
    {
        float k = Mathf.Clamp01((t - dashMoveDelay) / Mathf.Max(0.05f, dashMoveRamp));
        return maxRate * k * k;
    }

    /// <summary>
    /// Ładowanie czasem w powietrzu / na ścianie. Licznik rośnie tylko, gdy rower się porusza (szybciej niż dashMoveMinSpeed);
    /// wiszenie w miejscu go wstrzymuje, a zmiana stanu albo ziemia zeruje. Tempo: zero przez dashMoveDelay, potem rośnie
    /// z kwadratem czasu do maksimum – krótkie skoki nie dają prawie nic, długi lot i długa jazda po ścianie tak.
    /// </summary>
    public void UpdateMovementCharge(float dt, bool inAir, bool onWall, float speed)
    {
        if (!inAir) airMoveTime = 0f;
        if (!onWall) wallMoveTime = 0f;
        if (speed < dashMoveMinSpeed) return;
        if (inAir)
        {
            airMoveTime += dt;
            AddDashCharge(MoveRate(airMoveTime, dashAirMaxRate) * dt);
        }
        else if (onWall)
        {
            wallMoveTime += dt;
            AddDashCharge(MoveRate(wallMoveTime, dashWallMaxRate) * dt);
        }
    }

    /// <summary>Zużywa cały pasek na jeden dash; false, gdy nie jest jeszcze pełny.</summary>
    public bool TryUseDash()
    {
        if (!DashReady) return false;
        dashCharge = 0f;
        return true;
    }

    /// <summary>Aktywny tryb pedałowania.</summary>
    public PedalingMode Mode => mode;
    /// <summary>Klawisze nóg: przypisuje gracz w menu ustawień (Esc).</summary>
    public Key LeftKey => GameSettings.GetKey(GameAction.PedalLeft);
    public Key RightKey => GameSettings.GetKey(GameAction.PedalRight);
    public Key KeyOf(Foot foot) => foot == Foot.Left ? LeftKey : RightKey;

    /// <summary>Zmienia aktywny tryb pedałowania (stan skoku czyści się w następnej klatce).</summary>
    public void SetMode(PedalingMode newMode) { if (newMode != null) mode = newMode; }
    public static Foot Opposite(Foot f) => f == Foot.Left ? Foot.Right : f == Foot.Right ? Foot.Left : Foot.None;

    /// <summary>Aktualna prędkość roweru (m/s) – ustawia BikeController.</summary>
    public float Speed { get; set; }
    /// <summary>Noga naciska pedał (trwa skok) – napęd aktywny.</summary>
    public bool Pushing { get; set; }
    /// <summary>Noga ostatniego skoku (None, gdy seria jeszcze się nie zaczęła).</summary>
    public Foot StrokeFoot { get; set; }
    /// <summary>Noga, która właśnie wykonuje skok (None, gdy skok się skończył).</summary>
    public Foot ActiveFoot => Pushing ? StrokeFoot : Foot.None;
    /// <summary>Postęp bieżącego skoku 0..1 (1 = skończony).</summary>
    public float Progress { get; set; } = 1f;
    /// <summary>Mnożnik siły bieżącego skoku (ocena trafienia).</summary>
    public float Quality { get; set; } = 1f;
    /// <summary>Trwa seria pedałowania (inaczej pierwszy klik zaczyna nową bez oceny).</summary>
    public bool Engaged { get; set; }
    /// <summary>Ile kolejnych kliknięć było dobrych (idealnych, w oknie łaski lub startowych).</summary>
    public int HitStreak { get; set; }

    /// <summary>Ostatnia ocena kliknięcia, jej noga, czas (Time.time) i błąd (s; ujemny = za wcześnie).</summary>
    public Judgement LastJudgement { get; private set; }
    public Foot LastJudgedFoot { get; private set; }
    public float LastJudgementTime { get; private set; } = float.NegativeInfinity;
    public float LastError { get; private set; }
    /// <summary>Każda ocena kliknięcia: noga, ocena, błąd w sekundach (ujemny = za wcześnie), mnożnik mocy skoku.</summary>
    public event System.Action<Foot, Judgement, float, float> Judged;
    /// <summary>Zdarzenia pedałowania dla telemetrii (np. "judge_perfect L ...", "stroke_end").</summary>
    public event System.Action<string> Logged;

    /// <summary>Zgłasza ocenę kliknięcia (wywołuje tryb).</summary>
    public void Report(Foot foot, Judgement judgement, float error, float multiplier)
    {
        LastJudgement = judgement;
        LastJudgedFoot = foot;
        LastJudgementTime = Time.time;
        LastError = error;

        if (judgement == Judgement.Perfect) AddDashCharge(dashGainPerfectHit, "perfect");
        else if (judgement == Judgement.Good || judgement == Judgement.Start) AddDashCharge(dashGainGoodHit, judgement == Judgement.Start ? "start" : "good");

        Log($"judge_{judgement.ToString().ToLowerInvariant()} {(foot == Foot.Left ? "L" : "R")} err={error * 1000f:+0;-0;0}ms x{multiplier:0.00}");
        Judged?.Invoke(foot, judgement, error, multiplier);
    }

    public void Log(string message) => Logged?.Invoke(message);

    // ---- biegi

    public int FrontGear => frontIndex + 1;
    public int RearGear => rearIndex + 1;
    /// <summary>Liczba biegów w jednej kolejności (od najlżejszego do najcięższego).</summary>
    public int GearCount => order != null ? order.Length : chainrings.Length * cogs.Length;
    /// <summary>Miejsce aktualnego biegu w kolejności: 0 = najlżejszy.</summary>
    public int GearPosition => gearPos;
    /// <summary>Numer biegu od 1 (1 = najlżejszy).</summary>
    public int GearNumber => gearPos + 1;
    /// <summary>Obroty koła na jeden obrót korby (większe = cięższy bieg).</summary>
    public float GearRatio => RatioAtPosition(gearPos);

    /// <summary>
    /// Przełożenie, którym naprawdę jedziemy przy prędkości v: bieg gracza albo – bez biegów – przełożenie o szczytowej
    /// mocy (kadencja w połowie zakresu), ograniczone do zakresu przełożeń roweru.
    /// </summary>
    public float RatioFor(float v)
    {
        if (GameSettings.GearsEnabled || order == null || order.Length == 0) return GearRatio;
        float optimal = Mathf.Max(v, minEffectiveSpeed) / (wheelRadius * maxCrankOmega * 0.5f);
        return Mathf.Clamp(optimal, RatioAtPosition(0), RatioAtPosition(order.Length - 1));
    }

    /// <summary>Przełożenie biegu o danym miejscu w kolejności (0 = najlżejszy).</summary>
    public float RatioAtPosition(int pos)
    {
        int code = order[Mathf.Clamp(pos, 0, order.Length - 1)];
        return (float)chainrings[code / 100] / cogs[code % 100];
    }

    /// <summary>Wydajność pedałowania 0..1 na biegu o danym miejscu przy prędkości v.</summary>
    public float EfficiencyAtPosition(int pos, float v)
    {
        float x = Mathf.Clamp01(OmegaFor(RatioAtPosition(pos), v) / maxCrankOmega);
        return 4f * x * (1f - x);
    }

    /// <summary>Próg wydajności, od którego bieg jest optymalny (zielony).</summary>
    public float OptimumThreshold => sweetPowerFraction;

    /// <summary>Prędkość, względem której oceniamy biegi: na postoju i przy ruszaniu bierzemy prędkość startową.</summary>
    public float GearReferenceSpeed(float v) => Mathf.Max(v, startOptimumSpeed);

    float OmegaFor(float ratio, float v) => Mathf.Max(v, minEffectiveSpeed) / (ratio * wheelRadius);
    float CrankOmega(float v) => OmegaFor(RatioFor(v), v);
    public float CadenceRpm(float v) => CrankOmega(v) * 60f / (2f * Mathf.PI);
    /// <summary>Kadencja (obr/min), przy której moment spada do zera.</summary>
    public float MaxCadenceRpm => maxCrankOmega * 60f / (2f * Mathf.PI);

    /// <summary>Zakres kadencji (obr/min), w którym rowerzysta oddaje ≥ sweetPowerFraction szczytowej mocy.</summary>
    public Vector2 SweetCadenceRpm
    {
        get
        {
            float half = Mathf.Sqrt(1f - sweetPowerFraction) * 0.5f;
            return new Vector2((0.5f - half) * MaxCadenceRpm, (0.5f + half) * MaxCadenceRpm);
        }
    }

    /// <summary>Przyspieszenie od napędu (m/s^2) przy zadanym przełożeniu i prędkości, o ile ktoś pcha pedał.</summary>
    public float DriveAccelerationAt(float ratio, float v)
    {
        float torque = peakTorque * Mathf.Clamp01(1f - OmegaFor(ratio, v) / maxCrankOmega);
        return torque * drivetrainEfficiency / (ratio * wheelRadius) / totalMass;
    }

    /// <summary>Wydajność pedałowania 0..1 (ułamek szczytowej mocy) przy obecnym biegu i danej prędkości.</summary>
    public float PowerFraction(float v)
    {
        float x = Mathf.Clamp01(CrankOmega(v) / maxCrankOmega);
        return 4f * x * (1f - x);
    }

    void HookBikeEvents()
    {
        if (hookedBike != null) return;
        hookedBike = GetComponent<BikeController>();
        if (hookedBike != null) hookedBike.Logged += OnBikeLogged;
    }

    void OnBikeLogged(string msg)
    {
        if (string.IsNullOrEmpty(msg)) return;
        if (msg.StartsWith("land_boost")) AddDashCharge(dashGainDownhillLand, "downhill_land");
    }

    void OnDestroy()
    {
        if (hookedBike != null) hookedBike.Logged -= OnBikeLogged;
    }

    void Awake()
    {
        var codes = new System.Collections.Generic.List<int>();
        for (int f = 0; f < chainrings.Length; f++)
            for (int r = 0; r < cogs.Length; r++)
                codes.Add(f * 100 + r);
        codes.Sort((a, b) => ((float)chainrings[a / 100] / cogs[a % 100]).CompareTo((float)chainrings[b / 100] / cogs[b % 100]));
        order = PickGears(codes, Mathf.Clamp(gearCount, 2, codes.Count));
        SelectStartGear();
        if (mode == null) mode = GetComponent<PedalingMode>();
        var chosen = GameSettings.ChosenMode(this);
        if (chosen != null) mode = chosen;
        HookBikeEvents();
    }

    int[] PickGears(System.Collections.Generic.List<int> sorted, int count)
    {
        float Ratio(int code) => (float)chainrings[code / 100] / cogs[code % 100];
        if (count >= sorted.Count) return sorted.ToArray();
        float lo = Mathf.Log(Ratio(sorted[0])), hi = Mathf.Log(Ratio(sorted[sorted.Count - 1]));
        var picked = new System.Collections.Generic.List<int>();
        int from = 0;
        for (int i = 0; i < count; i++)
        {
            float target = lo + (hi - lo) * i / (count - 1);
            int best = -1;
            float bestDist = float.MaxValue;
            int last = sorted.Count - (count - i);
            for (int k = from; k <= last; k++)
            {
                float d = Mathf.Abs(Mathf.Log(Ratio(sorted[k])) - target);
                if (d < bestDist) { bestDist = d; best = k; }
            }
            picked.Add(sorted[best]);
            from = best + 1;
        }
        return picked.ToArray();
    }

    void SelectStartGear()
    {
        if (order == null) return;
        int best = 0;
        float bestEff = -1f;
        for (int i = 0; i < order.Length; i++)
        {
            float e = EfficiencyAtPosition(i, startOptimumSpeed);
            if (e > bestEff + 1e-4f) { bestEff = e; best = i; }
        }
        gearPos = best;
        ApplyGear();
    }

    void ApplyGear()
    {
        frontIndex = order[gearPos] / 100;
        rearIndex = order[gearPos] % 100;
    }

    public void Shift(int direction)
    {
        if (!GameSettings.GearsEnabled) return;
        int before = gearPos;
        gearPos = Mathf.Clamp(gearPos + direction, 0, order.Length - 1);
        ApplyGear();
        Log(gearPos == before ? $"shift_blocked {GearNumber}" : $"shift {before + 1}->{GearNumber}");
    }

    // ---- stamina

    public float Stamina => stamina;
    /// <summary>Czy gracz właśnie pedałuje (z krótkim zapasem na przerwę między pchnięciami).</summary>
    public bool Pedalling => Time.time - lastEffortTime < 0.8f;
    public float StaminaTrend { get; private set; }
    public float PedalSpeedFactor =>
        Mathf.Lerp(minPedalSpeedFactor, 1f, Mathf.Clamp01(stamina / penaltyStartStamina));

    public void AddStamina(float delta) => stamina = Mathf.Clamp01(stamina + delta);

    void UpdateStamina(float dt)
    {
        if (Pushing || Engaged)
            lastEffortTime = Time.time;

        float trend = 0f;
        if (Time.time - lastEffortTime > 0.5f) trend = staminaCoastRegen;
        else if (Engaged && HitStreak >= regenStreak) trend = staminaRegen;

        StaminaTrend = trend;
        stamina = Mathf.Clamp01(stamina + trend * dt);

        // Dobra jazda / pedałowanie w serii ładuje pasek dasha
        if (Engaged && (Pushing || tailLevel > 0.05f) && HitStreak >= 1 && Speed > 1f)
        {
            float streakBoost = Mathf.Clamp(1f + HitStreak * 0.08f, 1f, 1.8f);
            AddDashCharge(dashGainPerSecGoodPedaling * streakBoost * dt);
        }
    }

    // ---- tempo i napęd

    public float StrokeRate(float v)
    {
        float tempo = mode != null ? mode.TempoScale : 1f;
        return Mathf.Clamp(CrankOmega(v) / Mathf.PI * tempo, 1f / maxStrokeTime, 1f / minStrokeTime) * PedalSpeedFactor;
    }

    public float StrokeTime(float v) => 1f / StrokeRate(v);

    public float GetDriveAcceleration(float speed)
    {
        float level = (Pushing ? ProfileAt(Progress) * Quality : 0f) + tailLevel;
        if (level <= 0f) return 0f;
        // Zmęczony rowerzysta kręci wolniej i słabiej; skok trwa dłużej, ale za jednostkę czasu daje mniej.
        return DriveAccelerationAt(RatioFor(speed), speed) * level * PedalSpeedFactor;
    }

    public static float ProfileAt(float p) => Mathf.Sin(Mathf.PI * Mathf.Clamp01(p)) * (Mathf.PI * 0.5f);

    public void StartTail(float level)
    {
        if (tailTime <= 0f || level <= tailLevel) return;
        tailLevel = level;
    }

    public float DefaultTailLevel => tailFloor * Quality;
    public float TailFloor => tailFloor;
    public void ClearTail() => tailLevel = 0f;
    public void AdvanceCrank() => crankBase += 180f;

    public void Interrupt(float staminaLoss)
    {
        float keep = stamina;
        ResetState();
        stamina = Mathf.Clamp01(keep - staminaLoss);
        Log("interrupted");
    }

    public void ResetState()
    {
        SelectStartGear();
        StrokeFoot = Foot.None;
        Engaged = false;
        tailLevel = 0f;
        Progress = 1f;
        Quality = 1f;
        Pushing = false;
        stamina = 1f;
        dashCharge = 0f;
        StaminaTrend = 0f;
        lastEffortTime = float.NegativeInfinity;
        LastJudgement = Judgement.None;
        LastJudgementTime = float.NegativeInfinity;
        HitStreak = 0;
        if (mode != null) mode.ResetMode();
    }

    void Update()
    {
        if (Time.timeScale == 0f) return;
        float dt = Time.deltaTime;

        if (mode == null) mode = GetComponent<PedalingMode>();
        if (mode != appliedMode) { appliedMode = mode; ResetState(); }

        if (mode != null) mode.Tick(dt, Keyboard.current);

        if (tailLevel > 0f)
        {
            tailLevel *= Mathf.Exp(-dt / Mathf.Max(0.01f, tailTime));
            if (tailLevel < 0.01f) tailLevel = 0f;
        }

        UpdateStamina(dt);
        UpdateCrank(dt);
    }

    void UpdateCrank(float dt)
    {
        float target = crankBase + 180f * Progress;
        angle = Mathf.MoveTowards(angle, target, crankFollowSpeed * dt);
        if (crank != null) crank.localRotation = Quaternion.Euler(angle, 0f, 0f);

        Quaternion level = Quaternion.Euler(-angle, 0f, 0f);
        if (leftPedal != null) leftPedal.localRotation = level;
        if (rightPedal != null) rightPedal.localRotation = level;
    }
}