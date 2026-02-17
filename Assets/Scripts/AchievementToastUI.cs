using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public class AchievementToastUI : MonoBehaviour
{
    public Text toastText;
    public float showSeconds = 2.0f;

    private Coroutine co;

    private void Start()
    {
        if (toastText != null) toastText.gameObject.SetActive(false);

        if (AchievementManager.I != null)
            AchievementManager.I.OnAchievementUnlocked += HandleUnlocked;
    }

    private void OnDestroy()
    {
        if (AchievementManager.I != null)
            AchievementManager.I.OnAchievementUnlocked -= HandleUnlocked;
    }

    private void HandleUnlocked(AchievementManager.AchievementDef def)
    {
        if (toastText == null) return;

        if (co != null) StopCoroutine(co);
        co = StartCoroutine(Show(def));
    }

    private IEnumerator Show(AchievementManager.AchievementDef def)
    {
        toastText.gameObject.SetActive(true);
        toastText.text = $"업적 달성!\n{def.title}\n{def.desc}";
        yield return new WaitForSeconds(showSeconds);
        toastText.gameObject.SetActive(false);
    }
}
