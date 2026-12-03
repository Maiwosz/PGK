using System;
using System.Collections.Generic;
using UnityEngine;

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

public class Ghost : MonoBehaviour
{
    public enum Role
    {
        Recorder,
        Player
    }

    [Header("Rola komponentu")]
    public Role role = Role.Recorder;

    [Header("Ustawienia Recordera (na graczu)")]
    [Min(0.005f)]
    public float sampleInterval = 0.02f;
    public Transform targetTransform;
    public Ghost playerGhost;
    public KeyCode restartKey = KeyCode.R;
    public KeyCode finishKey = KeyCode.F;

    [Header("Ustawienia Playera (na duszku)")]
    public Ghost recorderGhost;
    public GameObject ghostVisualRoot;

    private readonly GhostRunData _currentRun = new GhostRunData();
    private GhostRunData _previousRun;
    private float _elapsedTime;
    private float _nextSampleTime;
    private bool _isRecording;

    private GhostRunData _runData;
    private float _playbackTime;
    private bool _isPlaying;
    private int _lastIndex;

    public GhostRunData PreviousRun => _previousRun;

    private void Awake()
    {
        if (role == Role.Recorder)
        {
            if (targetTransform == null)
                targetTransform = transform;
        }
        else
        {
            if (ghostVisualRoot == null)
                ghostVisualRoot = gameObject;

            SetVisible(false);
        }
    }

    private void Start()
    {
        if (role == Role.Recorder)
        {
            StartNewAttempt();
        }
    }

    private void Update()
    {
        if (role == Role.Recorder)
        {
            UpdateRecorder();
        }
        else
        {
            UpdatePlayer();
        }
    }

    private void UpdateRecorder()
    {
        if (Input.GetKeyDown(restartKey))
        {
            StartNewAttempt();
            return;
        }

        if (Input.GetKeyDown(finishKey))
        {
            FinishAttempt();
            return;
        }

        if (!_isRecording)
            return;

        _elapsedTime += Time.deltaTime;

        while (_elapsedTime >= _nextSampleTime)
        {
            RecordSample(_nextSampleTime);
            _nextSampleTime += sampleInterval;
        }
    }

    public void StartNewAttempt()
    {
        if (role != Role.Recorder)
            return;

        _currentRun.Clear();
        _elapsedTime = 0f;
        _nextSampleTime = 0f;
        _isRecording = true;

        RecordSample(0f);
        _nextSampleTime = sampleInterval;

        if (playerGhost != null && _previousRun != null && _previousRun.frames.Count > 0)
        {
            playerGhost.LoadAndPlay(_previousRun);
        }
    }

    public void FinishAttempt()
    {
        if (role != Role.Recorder || !_isRecording)
            return;

        _isRecording = false;
        RecordSample(_elapsedTime);
        _currentRun.totalTime = _elapsedTime;

        _previousRun = new GhostRunData
        {
            totalTime = _currentRun.totalTime,
            frames = new List<GhostFrame>(_currentRun.frames)
        };

        if (playerGhost != null)
        {
            playerGhost.StopPlayback();
        }
    }

    private void RecordSample(float timeStamp)
    {
        _currentRun.frames.Add(new GhostFrame(
            timeStamp,
            targetTransform.position,
            targetTransform.rotation
        ));
    }

    public void LoadAndPlay(GhostRunData runData)
    {
        _runData = runData;
        _playbackTime = 0f;
        _lastIndex = 0;

        bool hasFrames = _runData != null && _runData.frames.Count > 0;
        _isPlaying = hasFrames;
        SetVisible(hasFrames);

        if (hasFrames)
        {
            transform.position = _runData.frames[0].position;
            transform.rotation = _runData.frames[0].rotation;
        }
    }

    public void StopPlayback()
    {
        _isPlaying = false;
    }

    private void UpdatePlayer()
    {
        if (!_isPlaying || _runData == null || _runData.frames.Count == 0)
            return;

        _playbackTime += Time.deltaTime;
        ApplyPoseAtTime(_playbackTime);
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

    private void SetVisible(bool visible)
    {
        if (ghostVisualRoot != null && ghostVisualRoot.activeSelf != visible)
            ghostVisualRoot.SetActive(visible);
    }
}