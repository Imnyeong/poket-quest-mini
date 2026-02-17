using System;
using UnityEngine;
using UnityEngine.UI;

public class DexItemUI : MonoBehaviour
{
    public enum DexState
    {
        Unseen = 0,
        Seen = 1,
        Caught = 2
    }

    [Header("UI Refs")]
    public Image icon;
    public Text nameText;

    [Header("Optional")]
    public Text countText;
    public Sprite unknownSprite;

    [Header("Runtime")]
    public int dexId;

    public Action<int> onClick;

    public void Set(string displayName, Sprite spriteOrNull, DexState state, int caughtCount = 0)
    {
        if (nameText != null)
            nameText.text = displayName ?? "";

        if (icon != null)
        {
            Sprite finalSprite = spriteOrNull != null ? spriteOrNull : unknownSprite;

            if (finalSprite != null)
            {
                icon.enabled = true;
                icon.sprite = finalSprite;
            }
            else
            {
                icon.enabled = false;
                icon.sprite = null;
            }

            // ✅ Unseen/Seen은 검은 실루엣, Caught만 컬러
            icon.color = (state == DexState.Caught) ? Color.white : Color.black;
        }

        if (countText != null)
        {
            // Caught일 때만 포획 횟수 표시
            countText.text = (state == DexState.Caught && caughtCount > 1) ? $"x{caughtCount}" : "";
        }
    }

    public void OnClick()
    {
        onClick?.Invoke(dexId);
    }
}
