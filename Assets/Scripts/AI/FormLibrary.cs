using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public static class FormLibrary
{
    [Serializable]
    public sealed class Entry
    {
        public string id;
        public string name;
        public string animation_mode;
        public string movement_type;
        public string category;
    }

    private static readonly (string Asset, string Name, string Help)[] DefaultCatalog =
    {
        ("Fox", "小狐狸", "基础入门 · 均衡\n左键 爪击：快速横扫身前"),
        ("Firefly", "萤火灯笼", "炙毒连射样例 · 可复制到工坊\n展示：追踪二连射、燃烧与累计命中中毒减速、瞄准移动伤害区、易伤契约与击败加速"),
        ("RockDrum", "岩鼓巨人", "远距震波样例 · 可复制到工坊\n展示：15 格瞄准区域施法、高伤扩散冲击波与易伤契约返点"),
        ("WheelMouse", "飞轮鼠", "极速回旋样例 · 可复制到工坊\n展示：40 速大半径往返回旋飞轮与友军误伤契约"),
        ("Samurai", "黑甲武士", "瞬步居合样例 · 可复制到工坊\n展示：长按蓄力圆形高伤居合、6.6 格自身瞬移（含落点预览）与空招反噬契约"),
        ("BombCat", "炸弹猫", "爆弹诡术样例 · 可复制到工坊\n展示：高频弹射定时炸弹、易伤与友伤双契约、追踪换位与闪避埋雷陷阱"),
        ("Jellyfish", "海月水母", "星海辅助样例 · 可复制到工坊\n展示：5 秒高频辅助施法、群体高额治疗、移速与伤害双光环及净化")
    };

    private sealed class DefaultForm
    {
        internal readonly string Asset, Id, Name, Help;
        internal readonly byte[] Png;

        internal DefaultForm(string asset, string id, string name, string help, byte[] png)
        {
            Asset = asset;
            Id = id;
            Name = name;
            Help = help;
            Png = png;
        }

        internal Entry Entry() => new() { id = Id, name = Name, animation_mode = FormAtlas.FoxSheetMode };
    }

    private static List<DefaultForm> defaults;
    private static List<DefaultForm> Defaults => defaults ??= LoadDefaults();

    private static List<DefaultForm> LoadDefaults()
    {
        var result = new List<DefaultForm>(DefaultCatalog.Length);
        foreach (var (asset, name, help) in DefaultCatalog)
        {
            byte[] png = Resources.Load<TextAsset>("DefaultForms/" + asset)?.bytes;
            if (!FormAtlas.ValidHeader(png))
            {
                Debug.LogError($"默认形态「{name}」缺少有效图集。");
                if (asset != "Fox")
                    continue;
            }
            if (asset != "Fox" && DefaultWorkshopForms.Build(asset) is WorkshopDesign presetDesign)
            {
                try { png = WorkshopAtlas.Make(presetDesign, png); }
                catch (Exception error) when (IsReadFailure(error))
                { Debug.LogError($"默认工坊角色「{name}」打包失败：{error.Message}"); }
            }

            string id = asset == "Fox" ? string.Empty : FormAtlas.Hash(png);
            result.Add(new DefaultForm(asset, id, name, help, png));
        }
        return result;
    }

    private static DefaultForm FindDefault(string id)
    {
        foreach (DefaultForm form in Defaults)
            if (form.Id == id)
                return form;
        return null;
    }

    internal static bool IsDefault(Entry entry) => entry != null && FindDefault(entry.id) != null;
    internal static string DefaultHelp(Entry entry) => entry == null ? null : FindDefault(entry.id)?.Help;
    internal static List<Entry> DefaultEntries() => Defaults.ConvertAll(form => form.Entry());

    internal static void ApplyDefaultBalance(string atlasId, FormCombat combat)
    {
        // Balance the shipped forms after hashing so saved selections and favorites keep their IDs.
        if (combat?.version == 3 && FindDefault(atlasId) is DefaultForm preset)
            combat.ApplyDefaultBalance(preset.Asset);
    }

    // Hide former auto-imports by content ID. Player-created history remains available.
    private static readonly HashSet<string> RetiredPresetIds = new(StringComparer.Ordinal)
    {
        "0c760849bf3e04c592295fde3de1ad2cb799f3af2a5cbc2ca4756ee02c5ec9c5",
        "04ec1aaf058f752a55b9c8cf50f08b23c45e0b6b39ad37d72a07fbece4044567",
        "2e7de4b82362a249422a5e6ecb7f4330e9be4b1bd938e1b3c38717d5ffac3cbc",
        "fcb1ea4728b526d978beca4cd0ccc1b4c531bf5b404b4736a24244246a54dc3c",
        "7f8b0cfb2de5b74236d08e2c7ee31b92f4724f0673acc362bb4b990eda8bdc80",
        "26515537592afed204a6a48a01189a5b60e330f6ebdae2b95f7ce459cf6a0540",
        "3675b51a2f7545d45672702eb978c911e99b9d3d0d24688fd04bb326c7ca46f2"
    };

    private const string FavoritePrefix = "forms.favorite.";
    private const string NamePrefix = "forms.name.";
    private static string Folder => Path.Combine(Application.persistentDataPath, "AIForms");
    internal static event Action ContentsChanged;

    internal static bool IsFavorite(Entry entry) =>
        entry != null && PlayerPrefs.GetInt(FavoritePrefix + entry.id, 0) == 1;

    internal static void SetFavorite(Entry entry, bool value)
    {
        if (value)
            PlayerPrefs.SetInt(FavoritePrefix + entry.id, 1);
        else
            PlayerPrefs.DeleteKey(FavoritePrefix + entry.id);
        PlayerPrefs.Save();
    }

    internal static string CustomName(string id) => PlayerPrefs.GetString(NamePrefix + id);

    internal static void SetCustomName(Entry entry, string name)
    {
        string key = NamePrefix + entry.id;
        if (string.IsNullOrEmpty(name))
            PlayerPrefs.DeleteKey(key);
        else
            PlayerPrefs.SetString(key, name);
        PlayerPrefs.Save();
    }

    internal static bool IsReadFailure(Exception failure) => failure is IOException
        || failure is InvalidDataException || failure is ArgumentException || failure is UnauthorizedAccessException;

    internal static List<Entry> ListForBrowser(out string warning)
    {
        warning = null;
        try
        {
            return List();
        }
        catch (Exception failure) when (IsReadFailure(failure))
        {
            warning = "个人角色库无法读取，已显示默认角色。";
            return DefaultEntries();
        }
    }

    internal static Sprite LoadThumbnail(Entry entry)
    {
        Texture2D texture = null;
        try
        {
            byte[] png = Read(entry);
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!texture.LoadImage(png, true))
                throw new InvalidDataException("角色图集无法读取。");
            int cell = texture.width == FormAtlas.FoxWidth ? FormAtlas.Cell : texture.width / FormAtlas.Columns;
            return Sprite.Create(texture, new Rect(0, texture.height - cell, cell, cell), Vector2.one * .5f,
                100, 0, SpriteMeshType.FullRect);
        }
        catch (Exception failure) when (IsReadFailure(failure))
        {
            if (texture != null)
                FormAtlas.DestroyOwned(texture);
            return null;
        }
    }

    private static readonly Dictionary<string, bool> whiteboxKinds = new(StringComparer.Ordinal);

    internal static bool IsWhitebox(Entry entry)
    {
        if (entry == null || IsDefault(entry)) return false;
        if (entry.category != null) return entry.category == "whitebox";
        // Older library records have no category. Inspect their packed design once per content ID.
        if (!whiteboxKinds.TryGetValue(entry.id, out bool whitebox))
        {
            try { whitebox = FormCombat.Read(Read(entry))?.workshopWhitebox == true; }
            catch (Exception failure) when (IsReadFailure(failure)) { return false; }
            whiteboxKinds[entry.id] = whitebox;
        }
        entry.category = whitebox ? "whitebox" : "character";
        return whitebox;
    }

    internal static bool ContainsOrDeleted(string id) => ValidId(id) &&
        (File.Exists(Path.Combine(Folder, id + ".json")) || File.Exists(Path.Combine(Folder, id + ".deleted")));

    internal static bool Owns(string id) => string.IsNullOrEmpty(id) || FindDefault(id) != null
        || (ValidId(id) && File.Exists(Path.Combine(Folder, id + ".json"))
            && File.Exists(Path.Combine(Folder, id + ".png"))
            && !File.Exists(Path.Combine(Folder, id + ".deleted")));

    public static Entry Save(string name, byte[] png, string animationMode = null, string movementType = null)
    {
        if (!FormAtlas.ValidHeader(png))
            throw new InvalidDataException("生成服务返回了无效图集。");
        string id = FormAtlas.Hash(png);
        if (FindDefault(id) is DefaultForm preset)
            return preset.Entry();

        Directory.CreateDirectory(Folder);
        var entry = new Entry { id = id, name = name, animation_mode = animationMode, movement_type = movementType,
            category = FormCombat.Read(png)?.workshopWhitebox == true ? "whitebox" : "character" };
        // Publish metadata last so an interrupted save cannot leave a selectable missing image.
        File.WriteAllBytes(Path.Combine(Folder, entry.id + ".png"), png);
        string temporary = Path.Combine(Folder, entry.id + ".tmp");
        File.WriteAllText(temporary, JsonUtility.ToJson(entry));
        File.Copy(temporary, Path.Combine(Folder, entry.id + ".json"), true);
        File.Delete(temporary);
        File.Delete(Path.Combine(Folder, entry.id + ".deleted"));
        ContentsChanged?.Invoke();
        return entry;
    }

    public static void Delete(Entry entry)
    {
        if (IsDefault(entry))
            throw new InvalidDataException("默认形态不能删除。");
        if (entry == null || !ValidId(entry.id))
            throw new InvalidDataException("形态 ID 无效。");
        DeleteFiles(Folder, entry.id);
        PlayerPrefs.DeleteKey(FavoritePrefix + entry.id);
        PlayerPrefs.DeleteKey(NamePrefix + entry.id);
        ContentsChanged?.Invoke();
    }

    private static void DeleteFiles(string folder, string id)
    {
        string metadata = Path.Combine(folder, id + ".json");
        // Remove the library record first, then roll back if the image cannot be deleted.
        string deleted = Path.Combine(folder, id + ".deleted");
        File.Move(metadata, deleted);
        try
        {
            File.Delete(Path.Combine(folder, id + ".png"));
        }
        catch
        {
            File.Move(deleted, metadata);
            throw;
        }
    }

    public static List<Entry> List()
    {
        var result = DefaultEntries();
        if (!Directory.Exists(Folder))
            return result;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(Folder, "*.json"))
        {
            try
            {
                Entry entry = JsonUtility.FromJson<Entry>(File.ReadAllText(file));
                if (entry != null && ValidId(entry.id) && File.Exists(Path.Combine(Folder, entry.id + ".png"))
                    && !RetiredPresetIds.Contains(entry.id) && !IsDefault(entry)
                    && !File.Exists(Path.Combine(Folder, entry.id + ".deleted")) && ids.Add(entry.id))
                    result.Add(entry);
            }
            catch (Exception failure) when (IsReadFailure(failure))
            {
                Debug.LogWarning("一项本地形态记录无法读取。");
            }
        }
        return result;
    }

    public static byte[] Read(Entry entry)
    {
        if (entry != null && FindDefault(entry.id) is DefaultForm preset)
        {
            if (preset.Png == null)
                throw new InvalidDataException("默认狐狸预览图无法读取。");
            return (byte[])preset.Png.Clone();
        }
        if (entry == null || !ValidId(entry.id))
            throw new InvalidDataException("形态 ID 无效。");
        byte[] png = File.ReadAllBytes(Path.Combine(Folder, entry.id + ".png"));
        if (!FormAtlas.ValidHeader(png) || FormAtlas.Hash(png) != entry.id)
            throw new InvalidDataException("本地形态文件已损坏，请重新生成。");
        return png;
    }

    public static bool ValidId(string id)
    {
        if (id == null || id.Length != 64)
            return false;
        foreach (char character in id)
            if (!((character >= '0' && character <= '9') || (character >= 'a' && character <= 'f')))
                return false;
        return true;
    }
}
