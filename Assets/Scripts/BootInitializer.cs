using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class BootInitializer : MonoBehaviour
{
    [Header("UI")]
    public Slider progressBar;
    public Text progressText;

    [Header("Settings")]
    public int totalDexCount = 1025;
    public string nextSceneName = "Main";

    [Tooltip("요청 간 딜레이(서버/네트워크 안정용). 0.02~0.1 권장")]
    public float requestDelaySeconds = 0.02f;

    [Tooltip("실패 시 재시도 횟수")]
    public int retryCount = 2;

    // Paths
    private string namesCachePath;
    private string spritesDirPath;
    private string typesCachePath;
    private string captureRatesPath;
    private string doneMarkerPath;

    // ---- Save formats ----
    [Serializable] private class KoNameCache { public string[] names; }           // index=id
    [Serializable] private class TypeCache { public string[] types; }             // index=id, "grass|poison"
    [Serializable] private class CaptureRateCache { public int[] rates; }         // index=id, 0..255
    [Serializable] private class DoneMarker { public bool done; public int total; }

    // ---- PokeAPI JSON ----
    [Serializable]
    private class PokemonResponse
    {
        public Sprites sprites;
        public TypeSlot[] types;
    }
    [Serializable] private class Sprites { public string front_default; }
    [Serializable] private class TypeSlot { public TypeInfo type; }
    [Serializable] private class TypeInfo { public string name; }

    [Serializable]
    private class SpeciesResponse
    {
        public LocalizedName[] names;
        public int capture_rate; // ✅ 0..255
    }
    [Serializable] private class LocalizedName { public string name; public Language language; }
    [Serializable] private class Language { public string name; } // "ko"

    private void Awake()
    {
        namesCachePath = Path.Combine(Application.persistentDataPath, "dex_ko_names.json");
        spritesDirPath = Path.Combine(Application.persistentDataPath, "dex_sprites");
        typesCachePath = Path.Combine(Application.persistentDataPath, "dex_types.json");
        captureRatesPath = Path.Combine(Application.persistentDataPath, "dex_capture_rates.json");
        doneMarkerPath = Path.Combine(Application.persistentDataPath, "dex_cache_done.json");

        Directory.CreateDirectory(spritesDirPath);
    }

    private void Start()
    {
        StartCoroutine(InitRoutine());
    }

    private IEnumerator InitRoutine()
    {
        if (IsCacheDone())
        {
            SetProgress(1f, "초기화 완료 (캐시 존재)");
            yield return null;
            SceneManager.LoadScene(nextSceneName);
            yield break;
        }

        // Resume-capable arrays
        string[] koNames = new string[totalDexCount + 1];
        string[] typeJoined = new string[totalDexCount + 1];
        int[] captureRates = new int[totalDexCount + 1];

        LoadKoNamesIfExists(koNames);
        LoadTypesIfExists(typeJoined);
        LoadCaptureRatesIfExists(captureRates);

        int completed = CountCompleted(koNames, typeJoined, captureRates);

        for (int id = 1; id <= totalDexCount; id++)
        {
            bool wasComplete = IsCompleteForId(id, koNames, typeJoined, captureRates);

            yield return CacheOne(id, koNames, typeJoined, captureRates);

            bool isComplete = IsCompleteForId(id, koNames, typeJoined, captureRates);
            if (!wasComplete && isComplete) completed++;

            float p = completed / (float)totalDexCount;
            SetProgress(p, $"캐싱 중... {Mathf.RoundToInt(p * 100f)}% ({completed}/{totalDexCount})");

            if (requestDelaySeconds > 0f)
                yield return new WaitForSeconds(requestDelaySeconds);
        }

        MarkCacheDone();

        SetProgress(1f, "초기화 완료! 씬 이동 중...");
        yield return null;
        SceneManager.LoadScene(nextSceneName);
    }

    // ======================
    // Cache one id
    // ======================

    private IEnumerator CacheOne(int id, string[] koNames, string[] typeJoined, int[] captureRates)
    {
        bool nameOk = !string.IsNullOrEmpty(koNames[id]);
        bool rateOk = captureRates[id] > 0; // 대부분 0이 아닌 값이므로 0은 "미수집" 취급
        bool spriteOk = File.Exists(GetSpritePath(id));
        bool typeOk = !string.IsNullOrEmpty(typeJoined[id]);

        // 1) species -> ko name + capture_rate
        if (!nameOk || !rateOk)
        {
            string ko = null;
            int cap = 0;

            yield return FetchKoreanNameAndCaptureRate(id, (name, rate) =>
            {
                ko = name;
                cap = rate;
            });

            if (!nameOk && !string.IsNullOrEmpty(ko))
            {
                koNames[id] = ko;
                SaveKoNames(koNames);
                nameOk = true;
            }

            if (!rateOk && cap > 0)
            {
                captureRates[id] = cap;
                SaveCaptureRates(captureRates);
                rateOk = true;
            }
        }

        // 2) pokemon -> types + sprite url
        if (!spriteOk || !typeOk)
        {
            string spriteUrl = null;
            string joinedTypes = null;

            yield return FetchPokemonSpriteAndTypes(id, (url, types) =>
            {
                spriteUrl = url;
                joinedTypes = types;
            });

            if (!typeOk && !string.IsNullOrEmpty(joinedTypes))
            {
                typeJoined[id] = joinedTypes;
                SaveTypes(typeJoined);
                typeOk = true;
            }

            if (!spriteOk && !string.IsNullOrEmpty(spriteUrl))
            {
                bool saved = false;
                yield return DownloadAndSavePng(spriteUrl, GetSpritePath(id), v => saved = v);
                spriteOk = saved || File.Exists(GetSpritePath(id));
            }
        }
    }

    // ======================
    // Progress / Done marker
    // ======================

    private void SetProgress(float value01, string msg)
    {
        if (progressBar != null) progressBar.value = Mathf.Clamp01(value01);
        if (progressText != null) progressText.text = msg ?? "";
    }

    private bool IsCacheDone()
    {
        if (!File.Exists(doneMarkerPath)) return false;
        if (!TryLoadJson(doneMarkerPath, out DoneMarker marker)) return false;
        return marker != null && marker.done && marker.total == totalDexCount;
    }

    private void MarkCacheDone()
    {
        TryWriteJson(doneMarkerPath, new DoneMarker { done = true, total = totalDexCount });
    }

    // ======================
    // Paths / Load / Save
    // ======================

    private string GetSpritePath(int id) => Path.Combine(spritesDirPath, $"{id}.png");

    private void LoadKoNamesIfExists(string[] dest)
    {
        if (!File.Exists(namesCachePath)) return;
        if (!TryLoadJson(namesCachePath, out KoNameCache cache)) return;
        var src = cache?.names;
        if (src == null) return;

        int len = Mathf.Min(dest.Length, src.Length);
        for (int i = 0; i < len; i++) dest[i] = src[i];
    }

    private void SaveKoNames(string[] names)
    {
        TryWriteJson(namesCachePath, new KoNameCache { names = names });
    }

    private void LoadTypesIfExists(string[] dest)
    {
        if (!File.Exists(typesCachePath)) return;
        if (!TryLoadJson(typesCachePath, out TypeCache cache)) return;
        var src = cache?.types;
        if (src == null) return;

        int len = Mathf.Min(dest.Length, src.Length);
        for (int i = 0; i < len; i++) dest[i] = src[i];
    }

    private void SaveTypes(string[] types)
    {
        TryWriteJson(typesCachePath, new TypeCache { types = types });
    }

    private void LoadCaptureRatesIfExists(int[] dest)
    {
        if (!File.Exists(captureRatesPath)) return;
        if (!TryLoadJson(captureRatesPath, out CaptureRateCache cache)) return;
        var src = cache?.rates;
        if (src == null) return;

        int len = Mathf.Min(dest.Length, src.Length);
        for (int i = 0; i < len; i++) dest[i] = Mathf.Clamp(src[i], 0, 255);
    }

    private void SaveCaptureRates(int[] rates)
    {
        TryWriteJson(captureRatesPath, new CaptureRateCache { rates = rates });
    }

    private static bool TryLoadJson<T>(string path, out T result) where T : class
    {
        result = null;
        try
        {
            string json = File.ReadAllText(path);
            if (string.IsNullOrEmpty(json)) return false;
            result = JsonUtility.FromJson<T>(json);
            return result != null;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryWriteJson<T>(string path, T obj)
    {
        try
        {
            File.WriteAllText(path, JsonUtility.ToJson(obj));
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Failed to write json: {path} ({e.Message})");
            return false;
        }
    }

    // ======================
    // Completion counting
    // ======================

    private int CountCompleted(string[] koNames, string[] typeJoined, int[] captureRates)
    {
        int completed = 0;
        for (int id = 1; id <= totalDexCount; id++)
            if (IsCompleteForId(id, koNames, typeJoined, captureRates)) completed++;
        return completed;
    }

    private bool IsCompleteForId(int id, string[] koNames, string[] typeJoined, int[] captureRates)
    {
        bool nameOk = id >= 0 && id < koNames.Length && !string.IsNullOrEmpty(koNames[id]);
        bool typeOk = id >= 0 && id < typeJoined.Length && !string.IsNullOrEmpty(typeJoined[id]);
        bool spriteOk = File.Exists(GetSpritePath(id));
        bool rateOk = id >= 0 && id < captureRates.Length && captureRates[id] > 0;
        return nameOk && typeOk && spriteOk && rateOk;
    }

    // ======================
    // Fetch: Korean name + capture_rate (species)
    // ======================

    private IEnumerator FetchKoreanNameAndCaptureRate(int id, Action<string, int> onDone)
    {
        string url = $"https://pokeapi.co/api/v2/pokemon-species/{id}";
        string ko = null;
        int cap = 0;

        yield return RequestWithRetry(url, json =>
        {
            if (string.IsNullOrEmpty(json)) return;

            try
            {
                var species = JsonUtility.FromJson<SpeciesResponse>(json);
                ko = GetKoreanNameOrNull(species);
                cap = Mathf.Clamp(species.capture_rate, 0, 255);
            }
            catch
            {
                ko = null;
                cap = 0;
            }
        });

        onDone?.Invoke(ko, cap);
    }

    private static string GetKoreanNameOrNull(SpeciesResponse species)
    {
        if (species?.names == null) return null;
        foreach (var n in species.names)
        {
            if (n?.language != null && n.language.name == "ko")
                return n.name;
        }
        return null;
    }

    // ======================
    // Fetch: sprite url + types (pokemon)
    // ======================

    private IEnumerator FetchPokemonSpriteAndTypes(int id, Action<string, string> onDone)
    {
        string url = $"https://pokeapi.co/api/v2/pokemon/{id}";
        string spriteUrl = null;
        string joinedTypes = null;

        yield return RequestWithRetry(url, json =>
        {
            if (string.IsNullOrEmpty(json)) return;

            try
            {
                var data = JsonUtility.FromJson<PokemonResponse>(json);
                spriteUrl = data?.sprites != null ? data.sprites.front_default : null;

                if (data?.types != null && data.types.Length > 0)
                {
                    var list = new List<string>(2);
                    foreach (var t in data.types)
                    {
                        var name = t?.type?.name;
                        if (!string.IsNullOrEmpty(name))
                            list.Add(name);
                    }
                    joinedTypes = list.Count > 0 ? string.Join("|", list) : null;
                }
            }
            catch
            {
                spriteUrl = null;
                joinedTypes = null;
            }
        });

        onDone?.Invoke(spriteUrl, joinedTypes);
    }

    // ======================
    // Download & Save PNG
    // ======================

    private IEnumerator DownloadAndSavePng(string imageUrl, string savePath, Action<bool> onDone)
    {
        if (File.Exists(savePath))
        {
            onDone?.Invoke(true);
            yield break;
        }

        bool ok = false;

        for (int attempt = 0; attempt <= retryCount; attempt++)
        {
            using (var req = UnityWebRequestTexture.GetTexture(imageUrl))
            {
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    var tex = DownloadHandlerTexture.GetContent(req);
                    if (tex != null)
                    {
                        try
                        {
                            byte[] png = tex.EncodeToPNG();
                            File.WriteAllBytes(savePath, png);
                            ok = true;
                            break;
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning("Save PNG failed: " + e.Message);
                        }
                    }
                }
            }

            if (requestDelaySeconds > 0f)
                yield return new WaitForSeconds(requestDelaySeconds);
        }

        onDone?.Invoke(ok);
    }

    // ======================
    // Request helper
    // ======================

    private IEnumerator RequestWithRetry(string url, Action<string> onJson)
    {
        for (int attempt = 0; attempt <= retryCount; attempt++)
        {
            using (var req = UnityWebRequest.Get(url))
            {
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    onJson?.Invoke(req.downloadHandler.text);
                    yield break;
                }
            }

            if (requestDelaySeconds > 0f)
                yield return new WaitForSeconds(requestDelaySeconds);
        }

        onJson?.Invoke(null);
    }
}
