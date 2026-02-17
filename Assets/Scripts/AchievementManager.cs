using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public class AchievementManager : MonoBehaviour
{
    public static AchievementManager I { get; private set; }

    [Serializable]
    public class RewardState
    {
        public int bonusCatchChance;      // catchChance에 더해짐
        public float encounterGammaDelta; // encounterGamma에 더해짐(음수면 더 희귀하게)
    }

    [Serializable]
    public class AchievementDef
    {
        public string id;
        public string title;
        public string desc;

        // 조건 타입
        public ConditionType type;

        // 목표값(예: 10종 포획)
        public int target;

        // 부가 조건(예: capture_rate <= threshold)
        public int threshold;

        // 보상
        public int rewardBonusCatchChance;
        public float rewardEncounterGammaDelta;
    }

    public enum ConditionType
    {
        SeenSpecies,       // 발견한 "종" 누적(중복 없음)
        CaughtSpecies,     // 포획한 "종" 누적(중복 없음)
        TotalCaught,       // 총 포획 횟수 누적(중복 포함)
        CatchLowCaptureRate // capture_rate <= threshold인 포켓몬 1회 포획
    }

    [Serializable]
    private class SaveData
    {
        public string[] unlockedIds;
        public int seenSpecies;
        public int caughtSpecies;
        public int totalCaught;

        public RewardState rewards = new RewardState();
    }

    // 파일
    private string savePath;

    // 진행값(ExploreManager에서 “첫 발견/첫 포획/포획 시도” 때 이벤트로 올림)
    public int SeenSpeciesCount { get; private set; }
    public int CaughtSpeciesCount { get; private set; }
    public int TotalCaughtCount { get; private set; }

    public RewardState Rewards => _data.rewards;

    // 업적 DB
    private List<AchievementDef> defs;
    private HashSet<string> unlocked = new HashSet<string>();

    private SaveData _data = new SaveData();

    // 이벤트: UI 토스트/스탯 갱신용
    public event Action<AchievementDef> OnAchievementUnlocked;
    public event Action OnStatsChanged; // 보상으로 스탯이 바뀌면 발생

    public IReadOnlyList<AchievementDef> Definitions => defs;
    public bool IsUnlocked(string id) => unlocked != null && unlocked.Contains(id);
    public event Action OnProgressChanged;
    private void Awake()
    {
        if (I != null && I != this) { Destroy(gameObject); return; }
        I = this;
        DontDestroyOnLoad(gameObject);

        savePath = Path.Combine(Application.persistentDataPath, "dex_achievements.json");

        BuildDefinitions();
        LoadOrCreate();
    }

    public int GetProgressValue(AchievementDef def)
    {
        if (def == null) return 0;

        return def.type switch
        {
            ConditionType.SeenSpecies => SeenSpeciesCount,
            ConditionType.CaughtSpecies => CaughtSpeciesCount,
            ConditionType.TotalCaught => TotalCaughtCount,
            ConditionType.CatchLowCaptureRate => IsUnlocked(def.id) ? def.target : 0, // 0 or 1
            _ => 0
        };
    }

    public float GetProgress01(AchievementDef def)
    {
        if (def == null || def.target <= 0) return 0f;
        int v = Mathf.Clamp(GetProgressValue(def), 0, def.target);
        return v / (float)def.target;
    }
    // --------------------
    // Public API (ExploreManager에서 호출)
    // --------------------

    // "처음 발견 처리"가 일어났을 때만 호출해야 함 (중복 호출 금지)
    public void NotifyFirstSeenSpecies()
    {
        SeenSpeciesCount++;
        _data.seenSpecies = SeenSpeciesCount;
        EvaluateAndSave();
        OnProgressChanged?.Invoke();
    }

    // "처음 포획 처리"가 일어났을 때만 호출해야 함 (중복 호출 금지)
    public void NotifyFirstCaughtSpecies()
    {
        CaughtSpeciesCount++;
        _data.caughtSpecies = CaughtSpeciesCount;
        EvaluateAndSave();
        OnProgressChanged?.Invoke();
    }

    // 포획 성공할 때마다 호출(항상 1 증가)
    public void NotifyCaughtOnce(int pokemonId, int captureRate01_255)
    {
        TotalCaughtCount++;
        _data.totalCaught = TotalCaughtCount;

        // 특정 조건 업적(예: capture_rate 낮은 애 포획)
        EvaluateCatchLowCaptureRate(captureRate01_255);

        EvaluateAndSave();
        OnProgressChanged?.Invoke();
    }

    // --------------------
    // Definitions
    // --------------------

    private void BuildDefinitions()
    {
        // ✅ 여기서 업적/보상 설계하면 됨
        // 보상 설계 컨셉:
        // - 초반: catchChance +2~+5로 체감 확실히
        // - 중반: encounterGammaDelta를 -0.05~-0.15로 조정하면 “희귀가 더 희귀”해짐(원하면 반대로도 가능)

        defs = new List<AchievementDef>
        {
            new AchievementDef {
                id="seen_1", title="첫 발견", desc="포켓몬을 처음으로 발견했다!",
                type=ConditionType.SeenSpecies, target=1,
                rewardBonusCatchChance=2, rewardEncounterGammaDelta=0f
            },
            new AchievementDef {
                id="caught_1", title="첫 포획", desc="포켓몬을 처음으로 포획했다!",
                type=ConditionType.CaughtSpecies, target=1,
                rewardBonusCatchChance=3, rewardEncounterGammaDelta=0f
            },
            new AchievementDef {
                id="seen_50", title="도감 입문", desc="50종을 발견했다.",
                type=ConditionType.SeenSpecies, target=50,
                rewardBonusCatchChance=2, rewardEncounterGammaDelta=0f
            },
            new AchievementDef {
                id="caught_10", title="초보 트레이너", desc="10종을 포획했다.",
                type=ConditionType.CaughtSpecies, target=10,
                rewardBonusCatchChance=3, rewardEncounterGammaDelta=0f
            },
            new AchievementDef {
                id="caught_50", title="베테랑 트레이너", desc="50종을 포획했다.",
                type=ConditionType.CaughtSpecies, target=50,
                rewardBonusCatchChance=5, rewardEncounterGammaDelta=-0.05f
            },
            new AchievementDef {
                id="total_100", title="포획 마스터", desc="총 100마리를 포획했다.",
                type=ConditionType.TotalCaught, target=100,
                rewardBonusCatchChance=5, rewardEncounterGammaDelta=-0.05f
            },
            new AchievementDef {
                id="lowcr_1", title="어려운 상대", desc="포획률이 낮은 포켓몬을 포획했다.",
                type=ConditionType.CatchLowCaptureRate, target=1, threshold=45,
                rewardBonusCatchChance=0, rewardEncounterGammaDelta=-0.10f
            },
        };
    }

    // --------------------
    // Evaluate
    // --------------------

    private void EvaluateCatchLowCaptureRate(int cr)
    {
        // CatchLowCaptureRate 업적은 별도 판정: cr <= threshold면 달성
        foreach (var d in defs)
        {
            if (d.type != ConditionType.CatchLowCaptureRate) continue;
            if (unlocked.Contains(d.id)) continue;

            if (cr <= d.threshold)
            {
                Unlock(d);
            }
        }
    }

    private void EvaluateAll()
    {
        foreach (var d in defs)
        {
            if (unlocked.Contains(d.id)) continue;

            switch (d.type)
            {
                case ConditionType.SeenSpecies:
                    if (SeenSpeciesCount >= d.target) Unlock(d);
                    break;

                case ConditionType.CaughtSpecies:
                    if (CaughtSpeciesCount >= d.target) Unlock(d);
                    break;

                case ConditionType.TotalCaught:
                    if (TotalCaughtCount >= d.target) Unlock(d);
                    break;

                case ConditionType.CatchLowCaptureRate:
                    // 이건 NotifyCaughtOnce에서 별도 처리
                    break;
            }
        }
    }

    private void Unlock(AchievementDef d)
    {
        unlocked.Add(d.id);

        // 보상 적용
        bool statsChanged = false;

        if (d.rewardBonusCatchChance != 0)
        {
            _data.rewards.bonusCatchChance += d.rewardBonusCatchChance;
            statsChanged = true;
        }

        if (Mathf.Abs(d.rewardEncounterGammaDelta) > 0f)
        {
            _data.rewards.encounterGammaDelta += d.rewardEncounterGammaDelta;
            statsChanged = true;
        }

        OnAchievementUnlocked?.Invoke(d);
        if (statsChanged) OnStatsChanged?.Invoke();
    }

    private void EvaluateAndSave()
    {
        EvaluateAll();
        Save();
    }

    // --------------------
    // Save / Load
    // --------------------

    private void LoadOrCreate()
    {
        if (!File.Exists(savePath))
        {
            SeenSpeciesCount = 0;
            CaughtSpeciesCount = 0;
            TotalCaughtCount = 0;
            unlocked.Clear();
            Save();
            return;
        }

        try
        {
            var json = File.ReadAllText(savePath);
            var loaded = JsonUtility.FromJson<SaveData>(json);
            if (loaded == null) throw new Exception("SaveData parse failed");

            _data = loaded;

            SeenSpeciesCount = _data.seenSpecies;
            CaughtSpeciesCount = _data.caughtSpecies;
            TotalCaughtCount = _data.totalCaught;

            unlocked.Clear();
            if (_data.unlockedIds != null)
                foreach (var id in _data.unlockedIds)
                    if (!string.IsNullOrEmpty(id)) unlocked.Add(id);
        }
        catch
        {
            // 깨진 파일이면 새로
            SeenSpeciesCount = 0;
            CaughtSpeciesCount = 0;
            TotalCaughtCount = 0;
            unlocked.Clear();
            _data = new SaveData { rewards = new RewardState() };
            Save();
        }
    }

    private void Save()
    {
        try
        {
            _data.seenSpecies = SeenSpeciesCount;
            _data.caughtSpecies = CaughtSpeciesCount;
            _data.totalCaught = TotalCaughtCount;

            var arr = new string[unlocked.Count];
            unlocked.CopyTo(arr);
            _data.unlockedIds = arr;

            File.WriteAllText(savePath, JsonUtility.ToJson(_data));
        }
        catch (Exception e)
        {
            Debug.LogWarning("Failed to save achievements: " + e.Message);
        }
    }
}
