using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

[Serializable]
public struct GhostFrame
{
    public float time;
    public Vector3 position;
    public Quaternion rotation;

    public GhostFrame(float time, Vector3 position, Quaternion rotation)
    {
        this.time = time;
        this.position = position;
        this.rotation = rotation;
    }
}

[Serializable]
public class GhostRunData
{
    public float totalTime;
    public List<GhostFrame> frames = new List<GhostFrame>();

    public void Clear()
    {
        totalTime = 0f;
        frames.Clear();
    }
}

[DefaultExecutionOrder(200)]   // po MissionManager: duch rusza w tej samej klatce, w której rusza misja
public class Ghost : MonoBehaviour
{
    public enum Role
    {
        Recorder,
        Player
    }

    public enum ReplaySource
    {
        PreviousAttempt,
        BestWin,
        BestWinOrPrevious
    }

    [Header("Rola komponentu")]
    public Role role = Role.Recorder;

    [Header("Ustawienia Recordera (na graczu)")]
    [Min(0.005f)]
    public float sampleInterval = 0.02f;
    [Min(0f)]
    [Tooltip("Minimalny czas jazdy (s), po którym przerwana próba zapisze się jako duszek.")]
    public float minRecordedDuration = 0.5f;
    [Tooltip("Zapisuje na dysku najlepszy wygrany przejazd oraz poprzednią grę między uruchomieniami.")]
    public bool persistToDisk = true;
    public Transform targetTransform;
    public Ghost playerGhost;
    public MissionManager missionManager;
    public BikeController bikeController;

    [Header("Tryb bez MissionManagera (Input System)")]
    public Key fallbackRestartKey = Key.R;
    public Key fallbackFinishKey = Key.F;

    [Header("Ustawienia Playera (na duszku)")]
    public ReplaySource playbackMode = ReplaySource.PreviousAttempt;
    public Ghost recorderGhost;
    public GameObject ghostVisualRoot;
    [Tooltip("Wyłącza kolizje, fizykę, kamery i dźwięki na obiekcie duszka (bezpieczne przy duplikowaniu prefaba roweru).")]
    public bool disablePlayerExtras = true;

    [Header("Wygląd duszka (URP)")]
    [Tooltip("Automatycznie ustawia półprzezroczysty materiał i kolor zależny od typu przejazdu.")]
    public bool applyGhostVisual = true;
    [Range(0.05f, 1f)]
    public float ghostAlpha = 0.42f;
    public Color previousColor = new Color(0.25f, 0.72f, 1f, 1f);
    public Color bestColor = new Color(1f, 0.82f, 0.2f, 1f);
    [Range(0f, 1.5f)]
    public float emissionIntensity = 0.35f;

    private readonly GhostRunData _currentRun = new GhostRunData();
    private readonly List<Ghost> _playerGhosts = new List<Ghost>();
    private GhostRunData _previousRun;
    private GhostRunData _bestWinRun;

    private float _elapsedTime;
    private float _nextSampleTime;
    private bool _attemptStarted;
    private bool _attemptFinished;
    private bool _isRecording;
    private int _trackedAttempt = -1;

    private GhostRunData _runData;
    private float _playbackTime;
    private bool _isPlaying;
    private int _lastIndex;
    private Renderer[] _playerRenderers;
    private Material _ghostMaterial;

    public GhostRunData PreviousRun => _previousRun;
    public GhostRunData BestWinRun => _bestWinRun;

    private static string PreviousFilePath => Path.Combine(Application.persistentDataPath, "ghost_previous.json");
    private static string BestFilePath => Path.Combine(Application.persistentDataPath, "ghost_best.json");

    private void Awake()
    {
        if (role == Role.Recorder)
        {
            if (missionManager == null)
                missionManager = FindFirstObjectByType<MissionManager>();
            if (bikeController == null)
                bikeController = GetComponent<BikeController>() ?? FindFirstObjectByType<BikeController>();
            if (targetTransform == null)
                targetTransform = bikeController != null ? bikeController.transform : transform;

            CollectPlayerGhosts();

            if (persistToDisk)
                LoadSavedRuns();
        }
        else
        {
            if (recorderGhost == null)
                recorderGhost = FindPeerGhost(Role.Recorder);
            if (recorderGhost != null)
                recorderGhost.RegisterPlayerGhost(this);

            if (disablePlayerExtras)
                DisableExtraComponentsOnPlayer();

            CacheRenderers();
            ApplyGhostAppearance(playbackMode == ReplaySource.BestWin);
            SetVisible(false);
        }
    }

    private void OnDestroy()
    {
        if (_ghostMaterial != null)
        {
            Destroy(_ghostMaterial);
            _ghostMaterial = null;
        }
    }

    private void Start()
    {
        if (role == Role.Recorder)
        {
            _trackedAttempt = missionManager != null ? missionManager.Attempt : 0;
            PrepareNewAttempt();
        }
    }

    private void Update()
    {
        if (role == Role.Recorder)
        {
            UpdateRecorder();
        }
    }

    private void UpdateRecorder()
    {
        if (missionManager != null)
        {
            UpdateRecorderWithMission();
        }
        else
        {
            UpdateRecorderFallback();
        }
    }

    private void UpdateRecorderWithMission()
    {
        // Wykrycie restartu misji (np. klawisz R w BikeController -> MissionManager.Restart).
        if (missionManager.Attempt != _trackedAttempt)
        {
            if (_isRecording)
            {
                SaveCurrentRun(won: false, requireMinDuration: true);
            }

            _trackedAttempt = missionManager.Attempt;
            PrepareNewAttempt();
        }

        // Wygrana lub porażka kończy nagrywanie bieżącej próby.
        if (missionManager.CurrentPhase != MissionManager.Phase.Running)
        {
            if (!_attemptFinished)
            {
                FinishAttempt(won: missionManager.CurrentPhase == MissionManager.Phase.Won);
            }
            return;
        }

        // Misja czeka na pierwsze naciśnięcie pedału – duszek stoi na starcie i nie nagrywamy bezczynności.
        if (missionManager.Waiting)
            return;

        if (!_attemptStarted)
        {
            BeginRecordingAndPlayback();
        }

        StepRecording(Time.deltaTime);
    }

    private void UpdateRecorderFallback()
    {
        Keyboard kb = Keyboard.current;
        if (kb != null)
        {
            if (kb[fallbackRestartKey].wasPressedThisFrame)
            {
                if (_isRecording)
                {
                    SaveCurrentRun(won: false, requireMinDuration: true);
                }
                PrepareNewAttempt();
                return;
            }

            if (kb[fallbackFinishKey].wasPressedThisFrame)
            {
                FinishAttempt(won: false);
                return;
            }
        }

        if (!_attemptStarted)
        {
            if (bikeController == null || bikeController.Speed > 0.1f)
            {
                BeginRecordingAndPlayback();
            }
            else
            {
                return;
            }
        }

        StepRecording(Time.deltaTime);
    }

    private void StepRecording(float dt)
    {
        if (!_isRecording || dt <= 0f)
            return;

        _elapsedTime += dt;

        while (_elapsedTime >= _nextSampleTime)
        {
            RecordSample(_nextSampleTime);
            _nextSampleTime += sampleInterval;
        }

        // Duchy nie mają własnego zegara – pokazują dokładnie czas bieżącej próby.
        for (int i = 0; i < _playerGhosts.Count; i++)
        {
            if (_playerGhosts[i] != null)
                _playerGhosts[i].PlayAt(_elapsedTime);
        }
    }

    /// <summary>Przygotowuje nową próbę i ustawia duszka na pozycji startowej (jeszcze przed startem pedałowania).</summary>
    public void PrepareNewAttempt()
    {
        if (role != Role.Recorder)
            return;

        _currentRun.Clear();
        _elapsedTime = 0f;
        _nextSampleTime = 0f;
        _attemptStarted = false;
        _attemptFinished = false;
        _isRecording = false;

        for (int i = 0; i < _playerGhosts.Count; i++)
        {
            Ghost pg = _playerGhosts[i];
            if (pg == null) continue;

            GhostRunData runToPlay = GetRunForPlayback(pg.playbackMode, out bool isBest);
            if (runToPlay != null && runToPlay.frames.Count > 0)
            {
                pg.LoadPaused(runToPlay, isBest);
            }
            else
            {
                pg.HideAndStop();
            }
        }
    }

    /// <summary>Rozpoczyna faktyczne nagrywanie i odtwarzanie duszka w momencie startu jazdy.</summary>
    private void BeginRecordingAndPlayback()
    {
        _attemptStarted = true;
        _attemptFinished = false;
        _isRecording = true;
        _elapsedTime = 0f;

        RecordSample(0f);
        _nextSampleTime = sampleInterval;

        for (int i = 0; i < _playerGhosts.Count; i++)
        {
            Ghost pg = _playerGhosts[i];
            if (pg == null) continue;

            GhostRunData runToPlay = GetRunForPlayback(pg.playbackMode, out bool isBest);
            if (runToPlay != null && runToPlay.frames.Count > 0)
            {
                pg.LoadAndPlay(runToPlay, isBest);
            }
        }
    }

    public void StartNewAttempt()
    {
        PrepareNewAttempt();
        BeginRecordingAndPlayback();
    }

    public void FinishAttempt(bool won = false)
    {
        if (role != Role.Recorder || _attemptFinished)
            return;

        _attemptFinished = true;

        if (_isRecording)
        {
            _isRecording = false;
            RecordSample(_elapsedTime);
            SaveCurrentRun(won: won, requireMinDuration: false);
        }

        for (int i = 0; i < _playerGhosts.Count; i++)
        {
            if (_playerGhosts[i] != null)
                _playerGhosts[i].StopPlayback();
        }
    }

    private void SaveCurrentRun(bool won, bool requireMinDuration)
    {
        if (_currentRun.frames.Count < 2)
            return;

        if (requireMinDuration && _elapsedTime < minRecordedDuration)
            return;

        _currentRun.totalTime = _elapsedTime;
        GhostRunData copy = new GhostRunData
        {
            totalTime = _currentRun.totalTime,
            frames = new List<GhostFrame>(_currentRun.frames)
        };

        _previousRun = copy;
        if (persistToDisk)
            SaveRunToFile(PreviousFilePath, copy);

        if (won && (_bestWinRun == null || copy.totalTime < _bestWinRun.totalTime))
        {
            _bestWinRun = copy;
            if (persistToDisk)
                SaveRunToFile(BestFilePath, copy);
        }
    }

    private GhostRunData GetRunForPlayback(ReplaySource source, out bool isBest)
    {
        switch (source)
        {
            case ReplaySource.BestWin:
                isBest = true;
                return _bestWinRun;
            case ReplaySource.BestWinOrPrevious:
                isBest = _bestWinRun != null;
                return _bestWinRun ?? _previousRun;
            default:
                isBest = false;
                return _previousRun;
        }
    }

    private void RecordSample(float timeStamp)
    {
        if (targetTransform == null)
            return;

        _currentRun.frames.Add(new GhostFrame(
            timeStamp,
            targetTransform.position,
            targetTransform.rotation
        ));
    }

    public void LoadPaused(GhostRunData runData, bool isBestRun = false)
    {
        _runData = runData;
        _playbackTime = 0f;
        _lastIndex = 0;
        _isPlaying = false;

        bool hasFrames = _runData != null && _runData.frames.Count > 0;
        if (hasFrames)
            ApplyGhostAppearance(isBestRun);

        SetVisible(hasFrames);

        if (hasFrames)
        {
            transform.position = _runData.frames[0].position;
            transform.rotation = _runData.frames[0].rotation;
        }
    }

    public void LoadAndPlay(GhostRunData runData, bool isBestRun = false)
    {
        LoadPaused(runData, isBestRun);
        _isPlaying = _runData != null && _runData.frames.Count > 0;
    }

    public void StopPlayback()
    {
        _isPlaying = false;
    }

    public void HideAndStop()
    {
        _isPlaying = false;
        _runData = null;
        SetVisible(false);
    }

    /// <summary>Ustawia duszka w pozie z podanej chwili przejazdu (czas liczy recorder).</summary>
    public void PlayAt(float time)
    {
        if (!_isPlaying || _runData == null || _runData.frames.Count == 0)
            return;

        _playbackTime = time;
        ApplyPoseAtTime(time);
    }

    private void ApplyPoseAtTime(float t)
    {
        List<GhostFrame> frames = _runData.frames;
        int count = frames.Count;

        if (t <= frames[0].time)
        {
            transform.position = frames[0].position;
            transform.rotation = frames[0].rotation;
            return;
        }

        if (t >= frames[count - 1].time)
        {
            transform.position = frames[count - 1].position;
            transform.rotation = frames[count - 1].rotation;
            _isPlaying = false;
            return;
        }

        if (_lastIndex >= count - 1)
            _lastIndex = 0;

        while (_lastIndex < count - 2 && frames[_lastIndex + 1].time < t)
            _lastIndex++;

        while (_lastIndex > 0 && frames[_lastIndex].time > t)
            _lastIndex--;

        GhostFrame a = frames[_lastIndex];
        GhostFrame b = frames[_lastIndex + 1];

        float dt = b.time - a.time;
        float alpha = dt > 0.0001f ? Mathf.Clamp01((t - a.time) / dt) : 0f;

        transform.position = Vector3.Lerp(a.position, b.position, alpha);
        transform.rotation = Quaternion.Slerp(a.rotation, b.rotation, alpha);
    }

    private void CacheRenderers()
    {
        GameObject root = ghostVisualRoot != null ? ghostVisualRoot : gameObject;
        _playerRenderers = root.GetComponentsInChildren<Renderer>(true);
    }

    private void ApplyGhostAppearance(bool isBestRun)
    {
        if (!applyGhostVisual)
            return;

        if (_playerRenderers == null)
            CacheRenderers();

        if (_ghostMaterial == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                         ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                         ?? Shader.Find("Standard");
            if (shader == null)
                return;

            _ghostMaterial = new Material(shader) { name = "GhostRuntimeMaterial" };
            _ghostMaterial.SetFloat("_Surface", 1f); // Transparent w URP
            _ghostMaterial.SetFloat("_Blend", 0f);   // Alpha
            _ghostMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _ghostMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _ghostMaterial.SetInt("_ZWrite", 0);
            _ghostMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _ghostMaterial.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            _ghostMaterial.SetOverrideTag("RenderType", "Transparent");
            _ghostMaterial.renderQueue = (int)RenderQueue.Transparent;
        }

        Color baseColor = isBestRun ? bestColor : previousColor;
        Color translucent = new Color(baseColor.r, baseColor.g, baseColor.b, ghostAlpha);
        _ghostMaterial.SetColor("_BaseColor", translucent);
        _ghostMaterial.color = translucent;

        if (emissionIntensity > 0f)
        {
            _ghostMaterial.EnableKeyword("_EMISSION");
            _ghostMaterial.SetColor("_EmissionColor", new Color(baseColor.r, baseColor.g, baseColor.b, 1f) * emissionIntensity);
        }
        else
        {
            _ghostMaterial.DisableKeyword("_EMISSION");
        }

        for (int i = 0; i < _playerRenderers.Length; i++)
        {
            Renderer r = _playerRenderers[i];
            if (r == null) continue;

            r.shadowCastingMode = ShadowCastingMode.Off;
            int matCount = r.sharedMaterials.Length;
            if (matCount <= 1)
            {
                r.sharedMaterial = _ghostMaterial;
            }
            else
            {
                Material[] mats = new Material[matCount];
                for (int m = 0; m < matCount; m++)
                    mats[m] = _ghostMaterial;
                r.sharedMaterials = mats;
            }
        }
    }

    private void SetVisible(bool visible)
    {
        if (ghostVisualRoot != null && ghostVisualRoot != gameObject)
        {
            if (ghostVisualRoot.activeSelf != visible)
                ghostVisualRoot.SetActive(visible);
            return;
        }

        if (_playerRenderers == null)
            CacheRenderers();

        for (int i = 0; i < _playerRenderers.Length; i++)
        {
            if (_playerRenderers[i] != null)
                _playerRenderers[i].enabled = visible;
        }
    }

    private void DisableExtraComponentsOnPlayer()
    {
        foreach (Collider col in GetComponentsInChildren<Collider>(true))
            col.enabled = false;

        foreach (Rigidbody rb in GetComponentsInChildren<Rigidbody>(true))
        {
            rb.isKinematic = true;
            rb.detectCollisions = false;
        }

        foreach (Camera cam in GetComponentsInChildren<Camera>(true))
            cam.enabled = false;

        foreach (AudioListener listener in GetComponentsInChildren<AudioListener>(true))
            listener.enabled = false;

        foreach (AudioSource src in GetComponentsInChildren<AudioSource>(true))
            src.enabled = false;
    }

    public void RegisterPlayerGhost(Ghost pg)
    {
        if (pg != null && pg.role == Role.Player && !_playerGhosts.Contains(pg))
            _playerGhosts.Add(pg);
    }

    private void CollectPlayerGhosts()
    {
        _playerGhosts.Clear();
        RegisterPlayerGhost(playerGhost);

        Ghost[] all = FindObjectsByType<Ghost>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != this && all[i].role == Role.Player)
            {
                RegisterPlayerGhost(all[i]);
                if (playerGhost == null)
                    playerGhost = all[i];
            }
        }
    }

    private Ghost FindPeerGhost(Role targetRole)
    {
        Ghost[] all = FindObjectsByType<Ghost>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != this && all[i].role == targetRole)
                return all[i];
        }
        return null;
    }

    private void LoadSavedRuns()
    {
        _previousRun = LoadRunFromFile(PreviousFilePath);
        _bestWinRun = LoadRunFromFile(BestFilePath);
    }

    private static void SaveRunToFile(string path, GhostRunData data)
    {
        try
        {
            string json = JsonUtility.ToJson(data);
            File.WriteAllText(path, json);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Ghost] Nie udało się zapisać pliku duszka ({path}): {e.Message}");
        }
    }

    private static GhostRunData LoadRunFromFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            string json = File.ReadAllText(path);
            GhostRunData data = JsonUtility.FromJson<GhostRunData>(json);
            return data != null && data.frames != null && data.frames.Count > 1 ? data : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Ghost] Nie udało się wczytać pliku duszka ({path}): {e.Message}");
            return null;
        }
    }

    [ContextMenu("Wyczyść zapisane duszki")]
    public void ClearSavedGhosts()
    {
        _previousRun = null;
        _bestWinRun = null;
        if (File.Exists(PreviousFilePath)) File.Delete(PreviousFilePath);
        if (File.Exists(BestFilePath)) File.Delete(BestFilePath);
    }
}
