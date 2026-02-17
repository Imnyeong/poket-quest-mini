using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class AchievementPanelUI : MonoBehaviour
{
    [Header("Panel Root")]
    public GameObject panelRoot;
    public Button openButton;
    public Button closeButton;

    [Header("Summary")]
    public Text summaryText;

    [Header("List")]
    public Transform contentRoot;
    public AchievementItemUI itemPrefab;

    [Header("Options")]
    public bool sortUnlockedFirst = true;

    private readonly List<AchievementItemUI> spawned = new List<AchievementItemUI>();

    private void Start()
    {
        if (panelRoot != null) panelRoot.SetActive(false);

        if (openButton != null) openButton.onClick.AddListener(Open);
        if (closeButton != null) closeButton.onClick.AddListener(Close);

        Subscribe();
        Refresh();
    }

    private void OnDestroy()
    {
        Unsubscribe();
    }

    private void OnEnable()
    {
        Refresh();
    }

    private void Subscribe()
    {
        var mgr = AchievementManager.I;
        if (mgr == null) return;

        mgr.OnAchievementUnlocked += HandleUnlocked;
        mgr.OnStatsChanged += HandleStatsChanged;
        mgr.OnProgressChanged += HandleProgressChanged;
    }

    private void Unsubscribe()
    {
        var mgr = AchievementManager.I;
        if (mgr == null) return;

        mgr.OnAchievementUnlocked -= HandleUnlocked;
        mgr.OnStatsChanged -= HandleStatsChanged;
        mgr.OnProgressChanged -= HandleProgressChanged;
    }

    private void HandleUnlocked(AchievementManager.AchievementDef _)
    {
        Refresh();
    }

    private void HandleStatsChanged()
    {
        Refresh();
    }

    private void HandleProgressChanged()
    {
        // 패널이 닫혀있으면 굳이 리빌드 안 하고, 열려있을 때만 갱신하고 싶으면 여기 조건 걸면 됨
        Refresh();
    }

    public void Open()
    {
        if (panelRoot != null) panelRoot.SetActive(true);
        Refresh();
    }

    public void Close()
    {
        if (panelRoot != null) panelRoot.SetActive(false);
    }

    public void Refresh()
    {
        var mgr = AchievementManager.I;
        if (mgr == null) return;

        RefreshSummary(mgr);
        RefreshList(mgr);
    }

    private void RefreshSummary(AchievementManager mgr)
    {
        if (summaryText == null) return;

        var r = mgr.Rewards;
        summaryText.text =
            $"보상 요약\n" +
            $"- 포획 확률 보너스: +{r.bonusCatchChance}%\n" +
            $"- 출현 감마 보정: {r.encounterGammaDelta:+0.##;-0.##;0}";
    }

    private void RefreshList(AchievementManager mgr)
    {
        if (contentRoot == null || itemPrefab == null) return;

        for (int i = contentRoot.childCount - 1; i >= 0; i--)
            Destroy(contentRoot.GetChild(i).gameObject);

        spawned.Clear();

        var defs = mgr.Definitions;
        if (defs == null) return;

        List<AchievementManager.AchievementDef> ordered = new List<AchievementManager.AchievementDef>(defs);
        if (sortUnlockedFirst)
        {
            ordered.Sort((a, b) =>
            {
                bool au = mgr.IsUnlocked(a.id);
                bool bu = mgr.IsUnlocked(b.id);
                if (au == bu) return string.Compare(a.id, b.id, System.StringComparison.Ordinal);
                return au ? -1 : 1;
            });
        }

        foreach (var def in ordered)
        {
            bool unlocked = mgr.IsUnlocked(def.id);

            int v = mgr.GetProgressValue(def);
            int t = Mathf.Max(1, def.target);

            string progress = unlocked
                ? "달성 완료"
                : $"{Mathf.Clamp(v, 0, t)}/{t} ({mgr.GetProgress01(def) * 100f:0.#}%)";

            string desc = def.desc;

            if (def.type == AchievementManager.ConditionType.CatchLowCaptureRate)
                desc += $" (capture_rate ≤ {def.threshold})";

            string rewardStr = BuildRewardText(def);
            if (!string.IsNullOrEmpty(rewardStr))
                desc += $"\n보상: {rewardStr}";

            var ui = Instantiate(itemPrefab, contentRoot);
            ui.Set(def.title, desc, progress, unlocked);
            spawned.Add(ui);
        }
    }

    private string BuildRewardText(AchievementManager.AchievementDef def)
    {
        List<string> parts = new List<string>();

        if (def.rewardBonusCatchChance != 0)
            parts.Add($"+{def.rewardBonusCatchChance}% 포획");

        if (Mathf.Abs(def.rewardEncounterGammaDelta) > 0f)
            parts.Add($"출현 감마 {def.rewardEncounterGammaDelta:+0.##;-0.##;0}");

        return string.Join(", ", parts);
    }
}
