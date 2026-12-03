using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace SysMon;

/// <summary>Профиль обдува: набор кривых по каналам вентиляторов.</summary>
public sealed class FanProfile
{
    public string Name { get; set; } = "";
    public List<FanProfileEntry> Fans { get; set; } = new();
}

public sealed class FanProfileEntry
{
    public string Id { get; set; } = "";
    public CurveConfig Curve { get; set; }
}

/// <summary>
/// Хранилище профилей: папка profiles рядом с программой, по файлу на профиль.
/// Запись атомарная, как и у конфига.
/// </summary>
public static class FanProfileStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Directory =>
        Path.Combine(AppContext.BaseDirectory, "profiles");

    public static List<FanProfile> LoadAll()
    {
        var result = new List<FanProfile>();

        try
        {
            if (!System.IO.Directory.Exists(Directory)) return result;

            foreach (string file in System.IO.Directory.GetFiles(Directory, "*.json"))
            {
                try
                {
                    FanProfile profile = JsonSerializer.Deserialize<FanProfile>(
                        File.ReadAllText(file, Encoding.UTF8), Options);

                    if (profile?.Fans == null) continue;
                    if (string.IsNullOrWhiteSpace(profile.Name))
                        profile.Name = Path.GetFileNameWithoutExtension(file);

                    result.Add(profile);
                }
                catch { /* битый профиль пропускаем */ }
            }
        }
        catch { /* папки нет — профилей нет */ }

        return result.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool Save(FanProfile profile)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            string json = JsonSerializer.Serialize(profile, Options);
            string path = PathFor(profile.Name);
            string temp = path + ".tmp";

            File.WriteAllText(temp, json, new UTF8Encoding(false));

            if (File.Exists(path))
            {
                try { File.Replace(temp, path, null); }
                catch
                {
                    File.Copy(temp, path, true);
                    File.Delete(temp);
                }
            }
            else
            {
                File.Move(temp, path);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool Delete(string name)
    {
        try
        {
            string path = PathFor(name);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string PathFor(string name)
    {
        string safe = SafeFileName(name);
        return Path.Combine(Directory, safe + ".json");
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();

        foreach (char c in (name ?? "").Trim())
            sb.Append(invalid.Contains(c) ? '_' : c);

        string result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? "профиль" : result;
    }

    /// <summary>Снять профиль с текущего конфига: только управляемые каналы и их кривые.</summary>
    public static FanProfile Capture(AppConfig cfg, string name)
    {
        var profile = new FanProfile { Name = name };

        foreach (GroupConfig group in cfg.Groups ?? new List<GroupConfig>())
        {
            if (group?.Rows == null) continue;

            foreach (RowConfig row in group.Rows)
            {
                if (row == null || !row.Control || string.IsNullOrWhiteSpace(row.Id)) continue;
                if (row.Curve == null) continue;

                profile.Fans.Add(new FanProfileEntry
                {
                    Id = row.Id,
                    Curve = CloneCurve(row.Curve),
                });
            }
        }

        return profile;
    }

    /// <summary>Применить профиль к конфигу: каналы из профиля получают свои кривые.</summary>
    public static int Apply(AppConfig cfg, FanProfile profile)
    {
        if (profile?.Fans == null) return 0;

        var byId = new Dictionary<string, FanProfileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (FanProfileEntry entry in profile.Fans)
            if (entry != null && !string.IsNullOrWhiteSpace(entry.Id))
                byId[entry.Id] = entry;

        int applied = 0;

        foreach (GroupConfig group in cfg.Groups ?? new List<GroupConfig>())
        {
            if (group?.Rows == null) continue;

            foreach (RowConfig row in group.Rows)
            {
                if (row == null || !row.Control || string.IsNullOrWhiteSpace(row.Id)) continue;

                if (byId.TryGetValue(row.Id, out FanProfileEntry entry) && entry.Curve != null)
                {
                    row.Curve = CloneCurve(entry.Curve);
                    applied++;
                }
                else if (row.Curve != null)
                {
                    // канала нет в профиле — не оставляем его в чужом режиме
                    row.Curve.Enabled = false;
                }
            }
        }

        return applied;
    }

    private static CurveConfig CloneCurve(CurveConfig curve)
    {
        string json = JsonSerializer.Serialize(curve, Options);
        return JsonSerializer.Deserialize<CurveConfig>(json, Options);
    }
}
