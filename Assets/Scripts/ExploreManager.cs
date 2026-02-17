using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

public class ExploreManager : MonoBehaviour
{
    [Header("Main UI")]
    public Button exploreButton;
    public Button catchButton;
    public Button runButton;
    public Image monsterImage;
    public Text resultText;

    [Header("Dex Panel")]
    public GameObject dexPanel;
    public Button dexOpenButton;
    public Button dexCloseButton;

    [Header("Dex UI")]
    public Text dexCountText;

    [Header("Dex Scroll List")]
    public Transform dexContent;
    public DexItemUI dexItemPrefab;
    public Sprite unknownSprite;

    [Header("Dex Scroll")]
    public ScrollRect dexScrollRect;
    public RectTransform dexViewport;
    public float lazyLoadInterval = 0.15f;

    [Header("Settings")]
    public int totalDexCount = 1025;

    [Tooltip("기본 포획 확률(%) - capture_rate로 추가 보정됨")]
    [Range(0, 100)] public int catchChance = 60;

    [Header("CatchRate Tuning")]
    [Tooltip("capture_rate(0~255)를 (0~1)로 정규화 후 거듭제곱. >1이면 낮은 capture_rate가 더 어렵게 체감됨")]
    public float catchGamma = 1.2f;

    [Tooltip("포켓몬별 보정 적용 후에도 최소 배율(0~1) 보장")]
    [Range(0f, 1f)] public float catchMinScale = 0.35f;

    [Header("Encounter Tuning")]
    [Tooltip("출현 가중치: (capture_rate/255)^gamma. >1이면 낮은 capture_rate가 더 희귀해짐")]
    public float encounterGamma = 1.6f;

    [Tooltip("출현 가중치 최소값(0 방지). 너무 낮으면 특정 포켓몬이 거의 안나올 수 있음")]
    public float encounterMinWeight = 0.05f;

    [Header("Dex Detail Panel")]
    public GameObject dexDetailPanel;
    public Image detailIcon;
    public Text detailNameText;
    public Text detailStatusText;
    public Text detailTypesText;
    public Button detailCloseButton;

    // ---- Paths ----
    private string namesCachePath;
    private string spritesDirPath;
    private string typesCachePath;
    private string captureRatesPath;
    private string progressPath;

    // ---- Cache JSON ----
    [Serializable] private class KoNameCache { public string[] names; }
    [Serializable] private class TypeCache { public string[] types; }
    [Serializable] private class CaptureRateCache { public int[] rates; }

    private string[] koNames;
    private string[] typeJoined;
    private int[] captureRates; // 0..255

    // ---- Progress ----
    [Serializable]
    private class DexEntry
    {
        public int id;
        public bool seen;
        public bool caught;
        public int caughtCount;
    }

    [Serializable]
    private class ProgressCache
    {
        public bool[] seen;
        public bool[] caught;
        public int[] caughtCount;
        public int totalCaught;
        public int caughtSpecies;
        public int total;
    }

    private DexEntry[] dexEntries;
    private DexItemUI[] dexItemUIs;
    private readonly Dictionary<int, Sprite> spriteCache = new Dictionary<int, Sprite>();

    private int totalCaught = 0;
    private int caughtSpecies = 0;

    // encounter
    private int currentId = -1;
    private bool inEncounter = false;
    private bool currentWasUnseen = false;

    // dex lazy
    private float lazyLoadTimer = 0f;
    private bool dexOpen = false;

    // encounter weighted pick
    private float[] encounterPrefix;
    private float encounterTotal = 0f;

    private void Awake()
    {
        namesCachePath = Path.Combine(Application.persistentDataPath, "dex_ko_names.json");
        spritesDirPath = Path.Combine(Application.persistentDataPath, "dex_sprites");
        typesCachePath = Path.Combine(Application.persistentDataPath, "dex_types.json");
        captureRatesPath = Path.Combine(Application.persistentDataPath, "dex_capture_rates.json");

        progressPath = Path.Combine(Application.persistentDataPath, "dex_progress.json");
    }

    private void Start()
    {
        if (dexPanel != null) dexPanel.SetActive(false);
        if (dexDetailPanel != null) dexDetailPanel.SetActive(false);

        SetEncounterButtons(false);
        if (exploreButton != null) exploreButton.interactable = true;

        if (monsterImage != null) monsterImage.enabled = false;
        if (resultText != null) resultText.text = "탐험하기를 눌러봐!";

        LoadKoNamesOrFallback();
        LoadTypesOrFallback();
        LoadCaptureRatesOrFallback();

        BuildEncounterPrefixByCaptureRate();

        BuildDexSkeleton();
        LoadProgressOrFallback();

        BuildDexUI();
        RefreshDexUI();

        if (AchievementManager.I != null)
        {
            AchievementManager.I.OnStatsChanged += HandleAchievementStatsChanged;
        }

        if (detailCloseButton != null)
            detailCloseButton.onClick.AddListener(CloseDexDetail);
    }

    private void Update()
    {
        if (!dexOpen) return;
        if (dexScrollRect == null || dexViewport == null) return;

        lazyLoadTimer += Time.deltaTime;
        if (lazyLoadTimer >= lazyLoadInterval)
        {
            lazyLoadTimer = 0f;
            LazyLoadVisibleDexSprites();
        }
    }
    private void OnDestroy()
    {
        if (AchievementManager.I != null)
            AchievementManager.I.OnStatsChanged -= HandleAchievementStatsChanged;
    }
    private void HandleAchievementStatsChanged()
    {
        // 보상으로 encounterGammaDelta가 바뀌었을 수 있으니 prefix 재빌드
        BuildEncounterPrefixByCaptureRate();
    }

    // ======================
    // Encounter selection (weighted)
    // ======================

    private void BuildEncounterPrefixByCaptureRate()
    {
        encounterPrefix = new float[totalDexCount + 1];
        float sum = 0f;
        encounterPrefix[0] = 0f;

        for (int id = 1; id <= totalDexCount; id++)
        {
            int cr = (captureRates != null && id < captureRates.Length) ? captureRates[id] : 0;
            float t = Mathf.Clamp01(cr / 255f);

            float gamma = encounterGamma + (AchievementManager.I != null ? AchievementManager.I.Rewards.encounterGammaDelta : 0f);
            gamma = Mathf.Max(0.01f, gamma);

            float w = Mathf.Max(encounterMinWeight, Mathf.Pow(t, gamma));
            sum += w;
            encounterPrefix[id] = sum;
        }

        encounterTotal = sum;
        if (encounterTotal <= 0f)
            Debug.LogWarning("[Encounter] total weight is 0, fallback to uniform random.");
    }

    private int PickIdByCaptureRate()
    {
        if (encounterPrefix == null || encounterPrefix.Length != totalDexCount + 1 || encounterTotal <= 0f)
            return UnityEngine.Random.Range(1, totalDexCount + 1);

        float r = UnityEngine.Random.value * encounterTotal;

        int lo = 1, hi = totalDexCount;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (encounterPrefix[mid] > r) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    // ======================
    // Explore / Encounter
    // ======================

    public void OnExplore()
    {
        if (inEncounter) return;

        currentId = PickIdByCaptureRate();
        inEncounter = true;

        var state = GetState(currentId);
        currentWasUnseen = (state == DexItemUI.DexState.Unseen);

        bool reveal = !currentWasUnseen;

        if (monsterImage != null)
        {
            monsterImage.enabled = true;

            Sprite sp = GetSpriteForId(currentId, allowDiskLoad: true) ?? unknownSprite;
            monsterImage.sprite = sp;

            // 처음 본 포켓몬은 검정 실루엣
            monsterImage.color = reveal ? Color.white : Color.black;
        }

        if (resultText != null)
        {
            string encounterName = reveal ? GetKoNameOrQMark(currentId) : "???";

            // ✅ 출현 시점에서 미리 포획 확률 계산해서 표시
            float chance = GetFinalCatchChancePercent(currentId);
            // ✅ 줄바꿈 포함
            resultText.text = $"{encounterName} 가 출현했다!\n(포획 확률 {chance:0.#}%)";
        }

        SetEncounterButtons(true);
        if (exploreButton != null) exploreButton.interactable = false;
    }

    public void OnCatch()
    {
        if (!inEncounter || currentId < 1) return;

        SetEncounterButtons(false);

        // ✅ capture_rate 기반 포획 확률 계산
        float finalChance = GetFinalCatchChancePercent(currentId);
        bool success = UnityEngine.Random.value < (finalChance / 100f);

        if (success)
        {
            // ✅ 먼저 진행도 갱신(이 시점부터 caught=true, 이름 공개)
            MarkCaught(currentId);

            // ✅ 잡는 순간: 컬러 + 이름 즉시 전환
            if (monsterImage != null)
                monsterImage.color = Color.white;

            if (resultText != null)
                resultText.text = $"{GetKoNameOrQMark(currentId)} 를 잡았다! 🎉";
        }
        else
        {
            // 실패/도주 메시지는 "처음 본"이면 ??? 유지
            string nameForText = currentWasUnseen ? "???" : GetKoNameOrQMark(currentId);

            if (resultText != null)
                resultText.text = $"{nameForText} 가 도망쳤다...";

            // ✅ 조우했으니 발견 처리
            MarkSeen(currentId);
        }

        EndEncounter();
    }

    public void OnRun()
    {
        if (!inEncounter || currentId < 1) return;

        SetEncounterButtons(false);

        string nameForText = currentWasUnseen ? "???" : GetKoNameOrQMark(currentId);

        if (resultText != null)
            resultText.text = $"{nameForText} 에게서 도망쳤다!";

        MarkSeen(currentId);
        EndEncounter();
    }

    private float GetFinalCatchChancePercent(int id)
    {
        int bonus = (AchievementManager.I != null) ? AchievementManager.I.Rewards.bonusCatchChance : 0;
        float baseChance = Mathf.Clamp(catchChance + bonus, 0, 100);

        int cr = (captureRates != null && id >= 0 && id < captureRates.Length) ? captureRates[id] : 128;
        float t = Mathf.Clamp01(cr / 255f);

        // 낮은 capture_rate일수록 더 급격히 줄어드는 체감
        float shaped = Mathf.Pow(t, Mathf.Max(0.01f, catchGamma));

        // 최소 스케일 보장 + 비례 보정
        float scale = Mathf.Clamp01(catchMinScale + (1f - catchMinScale) * shaped);

        return Mathf.Clamp(baseChance * scale, 0f, 100f);
    }

    private void EndEncounter()
    {
        currentId = -1;
        inEncounter = false;
        currentWasUnseen = false;

        if (exploreButton != null) exploreButton.interactable = true;
    }

    private void SetEncounterButtons(bool active)
    {
        if (catchButton != null) catchButton.interactable = active;
        if (runButton != null) runButton.interactable = active;
    }

    // ======================
    // Dex Panel
    // ======================

    public void OnOpenDex()
    {
        if (dexPanel != null) dexPanel.SetActive(true);
        dexOpen = true;

        RefreshDexUI();
        LazyLoadVisibleDexSprites();
    }

    public void OnCloseDex()
    {
        if (dexPanel != null) dexPanel.SetActive(false);
        dexOpen = false;
    }

    // ======================
    // Build skeleton/UI
    // ======================

    private void BuildDexSkeleton()
    {
        dexEntries = new DexEntry[totalDexCount + 1];
        dexItemUIs = new DexItemUI[totalDexCount + 1];

        for (int id = 0; id <= totalDexCount; id++)
        {
            dexEntries[id] = new DexEntry
            {
                id = id,
                seen = false,
                caught = false,
                caughtCount = 0
            };
        }
    }

    private void BuildDexUI()
    {
        if (dexContent == null)
        {
            Debug.LogError("[BuildDexUI] dexContent is NULL.");
            return;
        }
        if (dexItemPrefab == null)
        {
            Debug.LogError("[BuildDexUI] dexItemPrefab is NULL.");
            return;
        }

        for (int i = dexContent.childCount - 1; i >= 0; i--)
            Destroy(dexContent.GetChild(i).gameObject);

        for (int id = 1; id <= totalDexCount; id++)
        {
            var item = Instantiate(dexItemPrefab, dexContent);
            item.dexId = id;
            item.unknownSprite = unknownSprite;
            item.onClick = OpenDexDetail;

            var state = GetState(id);

            // 초기엔 null로 두고, 열리면 LazyLoad가 채워줌(성능)
            item.Set(GetDexDisplayName(id), null, state, dexEntries[id].caughtCount);
            dexItemUIs[id] = item;
        }
    }

    private void RefreshDexUI()
    {
        if (dexCountText != null)
            dexCountText.text = $"도감: {caughtSpecies}/{totalDexCount}종  |  포획: {totalCaught}마리";
    }

    // ======================
    // Lazy load sprites (Unseen/Seen도 실루엣을 위해 로드 시도)
    // ======================

    private void LazyLoadVisibleDexSprites()
    {
        if (dexViewport == null || dexContent == null) return;

        Rect viewportRect = GetWorldRect(dexViewport);

        for (int i = 0; i < dexContent.childCount; i++)
        {
            var child = dexContent.GetChild(i) as RectTransform;
            if (child == null) continue;

            Rect childRect = GetWorldRect(child);
            if (!viewportRect.Overlaps(childRect)) continue;

            var item = child.GetComponent<DexItemUI>();
            if (item == null) continue;

            int id = item.dexId;
            if (!IsValidId(id)) continue;

            // 이미 실제 스프라이트가 들어가 있으면 스킵(unknownSprite만 들어간 경우는 계속 로드 시도)
            if (item.icon != null &&
                item.icon.sprite != null &&
                item.icon.sprite != unknownSprite)
            {
                continue;
            }

            var state = GetState(id);

            // ✅ Unseen/Seen/Caught 모두: 실제 스프라이트 로드 시도 -> DexItemUI가 검정/흰색 처리
            Sprite sp = GetSpriteForId(id, allowDiskLoad: true) ?? unknownSprite;

            item.unknownSprite = unknownSprite;
            item.Set(GetDexDisplayName(id), sp, state, dexEntries[id].caughtCount);
        }
    }

    private static Rect GetWorldRect(RectTransform rt)
    {
        Vector3[] corners = new Vector3[4];
        rt.GetWorldCorners(corners);
        Vector3 bl = corners[0];
        Vector3 tr = corners[2];
        return new Rect(bl.x, bl.y, tr.x - bl.x, tr.y - bl.y);
    }

    // ======================
    // Detail
    // ======================

    private void OpenDexDetail(int id)
    {
        if (!IsValidId(id)) return;
        if (dexDetailPanel == null) return;

        var entry = dexEntries[id];
        var state = GetState(id);

        if (detailNameText != null)
            detailNameText.text = GetDexDisplayName(id);

        // 상세 아이콘: Unseen/Seen도 실제 스프라이트를 쓰되, 색상은 상태에 따라
        Sprite sp = GetSpriteForId(id, allowDiskLoad: true) ?? unknownSprite;

        if (detailIcon != null)
        {
            detailIcon.enabled = (sp != null);
            if (sp != null) detailIcon.sprite = sp;

            // ✅ Unseen/Seen은 검정 실루엣, Caught는 컬러
            detailIcon.color = (state == DexItemUI.DexState.Caught) ? Color.white : Color.black;
        }

        if (detailStatusText != null)
        {
            if (state == DexItemUI.DexState.Unseen) detailStatusText.text = "미발견";
            else if (state == DexItemUI.DexState.Seen) detailStatusText.text = "발견";
            else detailStatusText.text = $"획득: x{Mathf.Max(1, entry.caughtCount)}";
        }

        // ✅ 타입은 Caught일 때만 공개
        if (detailTypesText != null)
        {
            detailTypesText.text = (state == DexItemUI.DexState.Caught)
                ? GetTypesText(id)
                : "타입: ???";
        }

        dexDetailPanel.SetActive(true);
    }

    public void CloseDexDetail()
    {
        if (dexDetailPanel != null) dexDetailPanel.SetActive(false);
    }

    // ======================
    // Progress mutations
    // ======================

    private void MarkSeen(int id)
    {
        if (!IsValidId(id)) return;

        var e = dexEntries[id];
        if (e == null) return;

        if (e.seen || e.caught) return;

        e.seen = true;
        if (AchievementManager.I != null)
            AchievementManager.I.NotifyFirstSeenSpecies();

        SaveProgressSafe();
        UpdateDexRow(id);
    }

    private void MarkCaught(int id)
    {
        if (!IsValidId(id)) return;

        var e = dexEntries[id];
        if (e == null) return;

        totalCaught++;

        bool wasCaught = e.caught;

        if (!wasCaught && AchievementManager.I != null)
            AchievementManager.I.NotifyFirstCaughtSpecies();

        // 포획 성공 1회(중복 포함)
        int cr = (captureRates != null && id >= 0 && id < captureRates.Length) ? captureRates[id] : 128;
        if (AchievementManager.I != null)
            AchievementManager.I.NotifyCaughtOnce(id, cr);

        e.seen = true;
        e.caught = true;
        e.caughtCount = Mathf.Max(0, e.caughtCount) + 1;

        if (!wasCaught) caughtSpecies++;

        SaveProgressSafe();
        UpdateDexRow(id);
        RefreshDexUI();
    }

    private void UpdateDexRow(int id)
    {
        if (!IsValidId(id)) return;

        var ui = (dexItemUIs != null && id < dexItemUIs.Length) ? dexItemUIs[id] : null;
        if (ui == null) return;

        var state = GetState(id);
        Sprite sp = GetSpriteForId(id, allowDiskLoad: true) ?? unknownSprite;

        ui.unknownSprite = unknownSprite;
        ui.Set(GetDexDisplayName(id), sp, state, dexEntries[id]?.caughtCount ?? 0);
    }

    // ======================
    // State / display rules
    // ======================

    private DexItemUI.DexState GetState(int id)
    {
        if (!IsValidId(id)) return DexItemUI.DexState.Unseen;
        var e = dexEntries[id];
        if (e == null) return DexItemUI.DexState.Unseen;

        if (e.caught) return DexItemUI.DexState.Caught;
        if (e.seen) return DexItemUI.DexState.Seen;
        return DexItemUI.DexState.Unseen;
    }

    private string GetDexDisplayName(int id)
    {
        // Unseen => ??? / Seen,Caught => name revealed
        var state = GetState(id);

        string name = "???";
        if (state != DexItemUI.DexState.Unseen)
            name = GetKoNameOrQMark(id);

        return $"#{id:0000} {name}";
    }

    private string GetKoNameOrQMark(int id)
    {
        if (koNames != null && id >= 0 && id < koNames.Length && !string.IsNullOrEmpty(koNames[id]))
            return koNames[id];
        return "???";
    }

    private bool IsValidId(int id)
    {
        return id >= 1 && id <= totalDexCount && dexEntries != null && id < dexEntries.Length;
    }

    // ======================
    // Cache load: Types / Names / CaptureRates
    // ======================

    private void LoadTypesOrFallback()
    {
        typeJoined = new string[totalDexCount + 1];

        if (!File.Exists(typesCachePath)) return;

        try
        {
            var cache = JsonUtility.FromJson<TypeCache>(File.ReadAllText(typesCachePath));
            if (cache?.types == null) return;

            int len = Mathf.Min(typeJoined.Length, cache.types.Length);
            for (int i = 0; i < len; i++) typeJoined[i] = cache.types[i];
        }
        catch { }
    }

    private void LoadKoNamesOrFallback()
    {
        koNames = new string[totalDexCount + 1];

        if (!File.Exists(namesCachePath))
        {
            Debug.LogWarning($"Ko names cache not found: {namesCachePath}. Using fallback ???");
            return;
        }

        try
        {
            string json = File.ReadAllText(namesCachePath);
            var cache = JsonUtility.FromJson<KoNameCache>(json);
            if (cache?.names == null) return;

            int len = Mathf.Min(koNames.Length, cache.names.Length);
            for (int i = 0; i < len; i++) koNames[i] = cache.names[i];
        }
        catch (Exception e)
        {
            Debug.LogWarning("Failed to load ko names cache: " + e.Message);
        }
    }

    private void LoadCaptureRatesOrFallback()
    {
        captureRates = new int[totalDexCount + 1];

        if (!File.Exists(captureRatesPath)) return;

        try
        {
            var cache = JsonUtility.FromJson<CaptureRateCache>(File.ReadAllText(captureRatesPath));
            if (cache?.rates == null) return;

            int len = Mathf.Min(captureRates.Length, cache.rates.Length);
            for (int i = 0; i < len; i++)
                captureRates[i] = Mathf.Clamp(cache.rates[i], 0, 255);
        }
        catch { }
    }

    // ======================
    // Types text
    // ======================

    private string TypeKo(string en) => en switch
    {
        "normal" => "노말",
        "fire" => "불꽃",
        "water" => "물",
        "electric" => "전기",
        "grass" => "풀",
        "ice" => "얼음",
        "fighting" => "격투",
        "poison" => "독",
        "ground" => "땅",
        "flying" => "비행",
        "psychic" => "에스퍼",
        "bug" => "벌레",
        "rock" => "바위",
        "ghost" => "고스트",
        "dragon" => "드래곤",
        "dark" => "악",
        "steel" => "강철",
        "fairy" => "페어리",
        _ => en
    };

    private string GetTypesText(int id)
    {
        if (typeJoined == null || id < 0 || id >= typeJoined.Length) return "타입: ?";
        var joined = typeJoined[id];
        if (string.IsNullOrEmpty(joined)) return "타입: ?";

        var parts = joined.Split('|');
        for (int i = 0; i < parts.Length; i++) parts[i] = TypeKo(parts[i]);

        return "타입: " + string.Join(" / ", parts);
    }

    // ======================
    // Sprite load
    // ======================

    private Sprite GetSpriteForId(int id, bool allowDiskLoad)
    {
        if (spriteCache.TryGetValue(id, out var cached) && cached != null)
            return cached;

        if (!allowDiskLoad) return null;

        string path = Path.Combine(spritesDirPath, $"{id}.png");
        if (!File.Exists(path)) return null;

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes)) return null;

            Sprite sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            spriteCache[id] = sp;
            return sp;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Failed to load sprite {id}: " + e.Message);
            return null;
        }
    }

    // ======================
    // Progress Save/Load (Safe)
    // ======================

    private void LoadProgressOrFallback()
    {
        totalCaught = 0;
        caughtSpecies = 0;

        if (!File.Exists(progressPath))
            return;

        try
        {
            var cache = JsonUtility.FromJson<ProgressCache>(File.ReadAllText(progressPath));
            if (cache == null) return;

            int len = totalDexCount + 1;

            if (cache.seen != null)
            {
                int n = Mathf.Min(len, cache.seen.Length);
                for (int i = 0; i < n; i++)
                {
                    if (i >= dexEntries.Length) break;
                    if (dexEntries[i] == null) dexEntries[i] = new DexEntry { id = i };
                    dexEntries[i].seen = cache.seen[i];
                }
            }

            if (cache.caught != null)
            {
                int n = Mathf.Min(len, cache.caught.Length);
                for (int i = 0; i < n; i++)
                {
                    if (i >= dexEntries.Length) break;
                    if (dexEntries[i] == null) dexEntries[i] = new DexEntry { id = i };
                    dexEntries[i].caught = cache.caught[i];
                }
            }

            if (cache.caughtCount != null)
            {
                int n = Mathf.Min(len, cache.caughtCount.Length);
                for (int i = 0; i < n; i++)
                {
                    if (i >= dexEntries.Length) break;
                    if (dexEntries[i] == null) dexEntries[i] = new DexEntry { id = i };
                    dexEntries[i].caughtCount = Mathf.Max(0, cache.caughtCount[i]);
                }
            }

            RecalculateTotalsAndFixCounts();
            SaveProgressSafe();
        }
        catch (Exception e)
        {
            Debug.LogWarning("Failed to load progress: " + e.Message);
        }
    }

    private void SaveProgressSafe()
    {
        try
        {
            if (dexEntries == null) return;

            int len = totalDexCount + 1;
            var seenArr = new bool[len];
            var caughtArr = new bool[len];
            var countArr = new int[len];

            for (int i = 0; i < len; i++)
            {
                if (i >= dexEntries.Length) break;
                var e = dexEntries[i];
                if (e == null) continue;

                seenArr[i] = e.seen;
                caughtArr[i] = e.caught;
                countArr[i] = Mathf.Max(0, e.caughtCount);
            }

            var cache = new ProgressCache
            {
                seen = seenArr,
                caught = caughtArr,
                caughtCount = countArr,
                totalCaught = totalCaught,
                caughtSpecies = caughtSpecies,
                total = totalDexCount
            };

            File.WriteAllText(progressPath, JsonUtility.ToJson(cache));
        }
        catch (Exception e)
        {
            Debug.LogWarning("Failed to save progress: " + e.Message);
        }
    }

    private void RecalculateTotalsAndFixCounts()
    {
        int species = 0;
        int caught = 0;

        for (int id = 1; id <= totalDexCount; id++)
        {
            var e = dexEntries[id];
            if (e == null) continue;

            if (e.caught)
            {
                species++;

                if (e.caughtCount <= 0) e.caughtCount = 1;
                caught += e.caughtCount;

                e.seen = true;
            }
        }

        caughtSpecies = species;
        totalCaught = caught;
    }
}
