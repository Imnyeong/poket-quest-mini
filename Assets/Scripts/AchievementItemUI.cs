using UnityEngine;
using UnityEngine.UI;

public class AchievementItemUI : MonoBehaviour
{
    public Text titleText;
    public Text descText;
    public Text progressText;
    public Text checkMarkText; // 선택 (없어도 됨)
    public Image background;   // 선택

    public void Set(string title, string desc, string progress, bool unlocked)
    {
        if (titleText != null) titleText.text = title ?? "";
        if (descText != null) descText.text = desc ?? "";
        if (progressText != null) progressText.text = progress ?? "";

        if (checkMarkText != null)
            checkMarkText.text = unlocked ? "✔" : "";

        // 선택: 달성 시 약간 밝게, 미달성 시 살짝 어둡게
        if (background != null)
            background.color = unlocked ? new Color(1f, 1f, 1f, 1f) : new Color(1f, 1f, 1f, 0.6f);
    }
}
