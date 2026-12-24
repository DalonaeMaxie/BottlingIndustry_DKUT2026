using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class LevelDefinition
{
    public string levelId = "level_1";
    public string title = "Stage 1: Power & Startup";
    [TextArea(1, 2)]
    public string description = "Verify main breaker and initialize the HMI control panel.";
    [Min(1)]
    public int totalSteps = 3;
}

[Serializable]
public class LevelProgressRecord
{
    public string levelId;
    public string title;
    public string description;
    public int totalSteps;
    public int completedSteps;
    public float timeSpentSeconds;
    public int mistakesCount;
    public bool isUnlocked;
    public bool isSolved;
    public string solvedUtc;

    public float CompletionRatio => totalSteps > 0
        ? Mathf.Clamp01((float)completedSteps / totalSteps)
        : (isSolved ? 1f : 0f);
}

[Serializable]
public class InstanceSaveData
{
    public string instanceId = "machine_instance_01";
    public string instanceName = "Industrial Assembly Line — Training Instance";
    public float totalTimeSpentSeconds;
    public int sessionCount;
    public string lastActiveUtc;
    public List<LevelProgressRecord> levels = new List<LevelProgressRecord>();
}

/// <summary>
/// Tracks user completion across levels/steps, active time spent, and accuracy,
/// persisting progress for the Home View dashboard.
/// </summary>
public class InstanceProgressTracker : MonoBehaviour
{
    [Header("Instance Configuration")]
    [SerializeField] private string instanceId = "machine_instance_01";
    [SerializeField] private string instanceName = "Industrial Assembly Line — Training Instance";
    [SerializeField] private bool persistProgress = true;
    [SerializeField] private bool keepAcrossScenes = true;

    [Header("Levels / Stages")]
    [SerializeField]
    private List<LevelDefinition> levelDefinitions = new List<LevelDefinition>
    {
        new LevelDefinition { levelId = "lvl_1", title = "1. Safety & Power-Up", description = "Inspect lockout status and energize main power.", totalSteps = 3 },
        new LevelDefinition { levelId = "lvl_2", title = "2. HMI Calibration", description = "Set operating pressure and temperature thresholds.", totalSteps = 4 },
        new LevelDefinition { levelId = "lvl_3", title = "3. Cycle Execution", description = "Run automated test cycle and verify sensor feedback.", totalSteps = 4 },
        new LevelDefinition { levelId = "lvl_4", title = "4. Fault Recovery", description = "Diagnose alarm condition and restore nominal state.", totalSteps = 3 }
    };

    public static InstanceProgressTracker Instance { get; private set; }
    public static event Action OnProgressUpdated;

    private const string SaveKeyPrefix = "InstanceProgress_";

    private InstanceSaveData saveData;
    private string activeLevelId;
    private float sessionTimeSeconds;
    private float autoSaveTimer;
    private bool dirty;

    public InstanceSaveData Data => saveData;
    public IReadOnlyList<LevelProgressRecord> Levels => saveData.levels;
    public float SessionTimeSeconds => sessionTimeSeconds;
    public float TotalTimeSpentSeconds => saveData.totalTimeSpentSeconds;

    public int TotalLevelsCount => saveData.levels.Count;

    public int SolvedLevelsCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < saveData.levels.Count; i++)
            {
                if (saveData.levels[i].isSolved)
                    count++;
            }
            return count;
        }
    }

    public int TotalStepsCount
    {
        get
        {
            int total = 0;
            for (int i = 0; i < saveData.levels.Count; i++)
                total += Mathf.Max(1, saveData.levels[i].totalSteps);
            return total;
        }
    }

    public int CompletedStepsCount
    {
        get
        {
            int done = 0;
            for (int i = 0; i < saveData.levels.Count; i++)
                done += Mathf.Clamp(saveData.levels[i].completedSteps, 0, Mathf.Max(1, saveData.levels[i].totalSteps));
            return done;
        }
    }

    public float OverallCompletionPercent
    {
        get
        {
            int total = TotalStepsCount;
            return total > 0 ? (CompletedStepsCount / (float)total) * 100f : 0f;
        }
    }

    public bool IsInstanceComplete => TotalLevelsCount > 0 && SolvedLevelsCount == TotalLevelsCount;

    public float AverageSecondsPerSolvedLevel
    {
        get
        {
            int solved = SolvedLevelsCount;
            if (solved == 0) return 0f;

            float solvedTime = 0f;
            for (int i = 0; i < saveData.levels.Count; i++)
            {
                if (saveData.levels[i].isSolved)
                    solvedTime += saveData.levels[i].timeSpentSeconds;
            }
            return solvedTime / solved;
        }
    }

    public float AccuracyPercent
    {
        get
        {
            int steps = CompletedStepsCount;
            int mistakes = 0;
            for (int i = 0; i < saveData.levels.Count; i++)
                mistakes += saveData.levels[i].mistakesCount;

            int attempts = steps + mistakes;
            return attempts > 0 ? (steps / (float)attempts) * 100f : 100f;
        }
    }

    public LevelProgressRecord CurrentActiveLevel
    {
        get
        {
            if (!string.IsNullOrEmpty(activeLevelId))
            {
                LevelProgressRecord explicitLevel = GetLevel(activeLevelId);
                if (explicitLevel != null && !explicitLevel.isSolved)
                    return explicitLevel;
            }

            for (int i = 0; i < saveData.levels.Count; i++)
            {
                if (!saveData.levels[i].isSolved)
                    return saveData.levels[i];
            }

            return saveData.levels.Count > 0 ? saveData.levels[saveData.levels.Count - 1] : null;
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        if (keepAcrossScenes)
            DontDestroyOnLoad(gameObject);

        LoadOrInitialize();
        saveData.sessionCount++;
        saveData.lastActiveUtc = DateTime.UtcNow.ToString("o");
        dirty = true;
    }

    private void Update()
    {
        if (IsActivelySolving())
        {
            float dt = Time.unscaledDeltaTime;
            sessionTimeSeconds += dt;
            saveData.totalTimeSpentSeconds += dt;

            LevelProgressRecord current = CurrentActiveLevel;
            if (current != null && !current.isSolved)
                current.timeSpentSeconds += dt;

            dirty = true;
        }

        if (persistProgress && dirty)
        {
            autoSaveTimer += Time.unscaledDeltaTime;
            if (autoSaveTimer >= 5f)
            {
                autoSaveTimer = 0f;
                SaveProgress();
            }
        }
    }

    private bool IsActivelySolving()
    {
        if (!Application.isFocused || IsInstanceComplete)
            return false;

        if (SessionRoleSelectionView.IsChoosingRole || !SessionRoleSelectionView.ShouldShowStudentHud)
            return false;

        if (DesktopSceneNavigation.IsSettingsOpen || HomeDashboardView.IsDashboardOpen)
            return false;

        return true;
    }

    public LevelProgressRecord GetLevel(string levelId)
    {
        for (int i = 0; i < saveData.levels.Count; i++)
        {
            if (string.Equals(saveData.levels[i].levelId, levelId, StringComparison.Ordinal))
                return saveData.levels[i];
        }
        return null;
    }

    /// <summary>Marks one or more steps complete on a specific level and unlocks the next level when solved.</summary>
    public void AdvanceStep(string levelId, int steps = 1)
    {
        LevelProgressRecord level = GetLevel(levelId);
        if (level == null || level.isSolved)
            return;

        level.isUnlocked = true;
        level.completedSteps = Mathf.Clamp(level.completedSteps + Mathf.Max(1, steps), 0, level.totalSteps);

        if (level.completedSteps >= level.totalSteps)
            MarkLevelSolvedInternal(level);

        dirty = true;
        SaveProgress();
        OnProgressUpdated?.Invoke();
    }

    /// <summary>Advances the currently active level by one step.</summary>
    public void AdvanceCurrentLevelStep(int steps = 1)
    {
        LevelProgressRecord current = CurrentActiveLevel;
        if (current != null)
            AdvanceStep(current.levelId, steps);
    }

    /// <summary>Immediately marks an entire level as solved.</summary>
    public void CompleteLevel(string levelId)
    {
        LevelProgressRecord level = GetLevel(levelId);
        if (level == null)
            return;

        level.isUnlocked = true;
        level.completedSteps = level.totalSteps;
        MarkLevelSolvedInternal(level);

        dirty = true;
        SaveProgress();
        OnProgressUpdated?.Invoke();
    }

    /// <summary>Logs an operator error/mistake on the specified or active level for accuracy tracking.</summary>
    public void RecordMistake(string levelId = null)
    {
        LevelProgressRecord target = string.IsNullOrEmpty(levelId) ? CurrentActiveLevel : GetLevel(levelId);
        if (target == null)
            return;

        target.mistakesCount++;
        dirty = true;
        OnProgressUpdated?.Invoke();
    }

    public void SelectActiveLevel(string levelId)
    {
        LevelProgressRecord level = GetLevel(levelId);
        if (level != null && level.isUnlocked)
        {
            activeLevelId = levelId;
            OnProgressUpdated?.Invoke();
        }
    }

    public void ResetProgress()
    {
        sessionTimeSeconds = 0f;
        activeLevelId = null;
        BuildFreshSaveData();
        dirty = true;
        SaveProgress();
        OnProgressUpdated?.Invoke();
    }

    private void MarkLevelSolvedInternal(LevelProgressRecord level)
    {
        level.isSolved = true;
        level.solvedUtc = DateTime.UtcNow.ToString("o");

        int index = saveData.levels.IndexOf(level);
        if (index >= 0 && index + 1 < saveData.levels.Count)
        {
            saveData.levels[index + 1].isUnlocked = true;
            activeLevelId = saveData.levels[index + 1].levelId;
        }
    }

    private void LoadOrInitialize()
    {
        string key = SaveKeyPrefix + instanceId;
        if (persistProgress && PlayerPrefs.HasKey(key))
        {
            string json = PlayerPrefs.GetString(key, string.Empty);
            if (!string.IsNullOrEmpty(json))
            {
                InstanceSaveData loaded = JsonUtility.FromJson<InstanceSaveData>(json);
                if (loaded != null && loaded.levels != null && loaded.levels.Count > 0)
                {
                    saveData = loaded;
                    SyncDefinitionsWithLoadedData();
                    return;
                }
            }
        }

        BuildFreshSaveData();
    }

    private void BuildFreshSaveData()
    {
        saveData = new InstanceSaveData
        {
            instanceId = instanceId,
            instanceName = instanceName,
            totalTimeSpentSeconds = 0f,
            sessionCount = 0,
            lastActiveUtc = DateTime.UtcNow.ToString("o"),
            levels = new List<LevelProgressRecord>()
        };

        for (int i = 0; i < levelDefinitions.Count; i++)
        {
            LevelDefinition def = levelDefinitions[i];
            saveData.levels.Add(new LevelProgressRecord
            {
                levelId = def.levelId,
                title = def.title,
                description = def.description,
                totalSteps = Mathf.Max(1, def.totalSteps),
                completedSteps = 0,
                timeSpentSeconds = 0f,
                mistakesCount = 0,
                isUnlocked = i == 0,
                isSolved = false
            });
        }
    }

    private void SyncDefinitionsWithLoadedData()
    {
        saveData.instanceName = instanceName;
        for (int i = 0; i < levelDefinitions.Count; i++)
        {
            LevelDefinition def = levelDefinitions[i];
            LevelProgressRecord existing = GetLevel(def.levelId);
            if (existing != null)
            {
                existing.title = def.title;
                existing.description = def.description;
                existing.totalSteps = Mathf.Max(1, def.totalSteps);
            }
            else
            {
                saveData.levels.Add(new LevelProgressRecord
                {
                    levelId = def.levelId,
                    title = def.title,
                    description = def.description,
                    totalSteps = Mathf.Max(1, def.totalSteps),
                    isUnlocked = i == 0
                });
            }
        }
    }

    public void SaveProgress()
    {
        if (!persistProgress || saveData == null)
            return;

        saveData.lastActiveUtc = DateTime.UtcNow.ToString("o");
        string json = JsonUtility.ToJson(saveData);
        PlayerPrefs.SetString(SaveKeyPrefix + instanceId, json);
        PlayerPrefs.Save();
        dirty = false;
    }

    public static string FormatDuration(float totalSeconds)
    {
        if (totalSeconds < 0f) totalSeconds = 0f;
        TimeSpan span = TimeSpan.FromSeconds(totalSeconds);
        if (span.TotalHours >= 1.0)
            return $"{(int)span.TotalHours}h {span.Minutes:D2}m {span.Seconds:D2}s";
        return $"{span.Minutes:D2}m {span.Seconds:D2}s";
    }

    private void OnApplicationQuit()
    {
        SaveProgress();
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            SaveProgress();
            Instance = null;
        }
    }
}