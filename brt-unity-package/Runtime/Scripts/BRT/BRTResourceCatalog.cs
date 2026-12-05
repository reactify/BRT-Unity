using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

public enum BRTResourceType
{
    HRTF,
    NFC,
    BRIR,
    Directivity
}

/// <summary>
/// Lists the SOFA files bundled under Resources/Data (stored with a .bytes extension).
/// Files whose names differ only in the sample rate ("Foo_44100Hz.sofa", "Foo_48000Hz.sofa") are
/// versions of the same data; configurations select one and use the version for the output rate
/// (see BRT.ResourceSelection and BRT.BRTSystem.PlanResource).
/// </summary>
public static class BRTResourceCatalog
{
    /// <summary>SOFA file names per type (e.g. "BRIR_Library_48000Hz.sofa"), sorted.</summary>
    public static string[] HRTF;
    public static string[] NFC;
    public static string[] BRIR;
    public static string[] Directivity;

    public const string HRTFResourceFolder = "Data/HRTF/";
    public const string BRIRResourceFolder = "Data/BRIR/";
    public const string DirectivityResourceFolder = "Data/Directivity/";
    public const string NFCFilterResourceFolder = "Data/SOSFilters/";

    private static bool _built;

    // A trailing sample rate in a file name: _44100Hz, _48000Hz, _44100, _44.1Khz, _48Khz, _96Khz
    private static readonly Regex SampleRateSuffix = new(
        @"^(?<stem>.+)_(?<value>\d+(?:\.\d+)?)(?<kilo>k)?(?:hz)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static void Rebuild()
    {
        HRTF = Load(HRTFResourceFolder);
        NFC = Load(NFCFilterResourceFolder);
        BRIR = Load(BRIRResourceFolder);
        Directivity = Load(DirectivityResourceFolder);

        _built = true;
    }

    public static void Ensure()
    {
        if (!_built)
            Rebuild();
    }

    public static string Folder(BRTResourceType type) => type switch
    {
        BRTResourceType.HRTF => HRTFResourceFolder,
        BRTResourceType.NFC => NFCFilterResourceFolder,
        BRTResourceType.BRIR => BRIRResourceFolder,
        BRTResourceType.Directivity => DirectivityResourceFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static string[] Files(BRTResourceType type)
    {
        Ensure();
        return type switch
        {
            BRTResourceType.HRTF => HRTF,
            BRTResourceType.NFC => NFC,
            BRTResourceType.BRIR => BRIR,
            BRTResourceType.Directivity => Directivity,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }

    public static bool Contains(BRTResourceType type, string file) =>
        !string.IsNullOrEmpty(file) && Array.IndexOf(Files(type), file) >= 0;

    public static string GetHRTF(int index) => Get(BRTResourceType.HRTF, index);
    public static string GetNFC(int index) => Get(BRTResourceType.NFC, index);
    public static string GetBRIR(int index) => Get(BRTResourceType.BRIR, index);
    public static string GetDirectivity(int index) => Get(BRTResourceType.Directivity, index);

    /// <summary>File name at <paramref name="index"/> in <see cref="Files"/>, or null.</summary>
    public static string Get(BRTResourceType type, int index)
    {
        var files = Files(type);
        return files != null && index >= 0 && index < files.Length ? files[index] : null;
    }

    /// <summary>Resources path (without the .bytes extension) of a file.</summary>
    public static string ResourcePath(BRTResourceType type, string file) => Folder(type) + file;

    /// <summary>
    /// Other files in the same folder whose names differ from <paramref name="file"/> only in the
    /// sample rate (e.g. "Foo_44100Hz.sofa" for "Foo_48000Hz.sofa"), taken to be the same data.
    /// The name says nothing about the file's real rate, which is read from the file when it's used.
    /// </summary>
    public static IEnumerable<string> SameNameAtOtherRates(BRTResourceType type, string file)
    {
        var (stem, rate) = SplitSampleRate(file);
        if (rate == 0)
            yield break;

        foreach (var other in Files(type))
        {
            if (other == file)
                continue;

            var (otherStem, otherRate) = SplitSampleRate(other);
            if (otherRate != 0 && otherStem == stem)
                yield return other;
        }
    }

    /// <summary>A file and its versions at other sample rates, sorted by the rate in their names.</summary>
    public static string[] Versions(BRTResourceType type, string file) =>
        new[] { file }.Concat(SameNameAtOtherRates(type, file))
            .OrderBy(f => SplitSampleRate(f).sampleRate).ThenBy(f => f, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// The files of a type grouped by data: one group per name without the sample rate, each
    /// sorted by rate. Groups are sorted by name.
    /// </summary>
    public static List<(string name, string[] files)> Groups(BRTResourceType type) =>
        Files(type)
            .GroupBy(f => SplitSampleRate(f).sampleRate == 0 ? (GroupName(f), f) : (GroupName(f), null))
            .OrderBy(g => g.Key.Item1, StringComparer.Ordinal)
            .Select(g => (g.Key.Item1, g.OrderBy(f => SplitSampleRate(f).sampleRate).ThenBy(f => f, StringComparer.Ordinal).ToArray()))
            .ToList();

    /// <summary>A file's name without the sample rate and ".sofa": "Foo" for "Foo_48000Hz.sofa".</summary>
    public static string GroupName(string file) => SplitSampleRate(file).stem;

    /// <summary>
    /// Configurations used to store an index into the alphabetical list of files in a
    /// resource folder. Returns the file name at that index, or null.
    /// </summary>
    public static string FileFromLegacyIndex(BRTResourceType type, int index)
    {
        if (index < 0)
            return null;

        // Same list and ordering as the index-based catalog used.
        var files = LoadFileNames(Folder(type)).OrderBy(x => x).ToArray();
        return index < files.Length ? files[index] : null;
    }

    /// <summary>
    /// Splits "Foo_48000Hz.sofa" into ("Foo", 48000). Returns rate 0 if the name carries no
    /// sample rate. This only reads the name; it says nothing about the file's contents.
    /// </summary>
    public static (string stem, int sampleRate) SplitSampleRate(string file)
    {
        var name = file.EndsWith(".sofa", StringComparison.OrdinalIgnoreCase)
            ? file.Substring(0, file.Length - ".sofa".Length)
            : file;

        var match = SampleRateSuffix.Match(name);
        if (match.Success &&
            double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            bool kilo = match.Groups["kilo"].Success;
            int rate = (int)Math.Round(kilo ? value * 1000.0 : value);

            // Without a "k", only accept plausible audio rates so names like "..._fir_512" are left alone.
            if (kilo || (rate >= 8000 && match.Groups["value"].Value.IndexOf('.') < 0))
                return (match.Groups["stem"].Value, rate);
        }

        return (name, 0);
    }

    private static string[] Load(string folder)
    {
        return LoadFileNames(folder).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<string> LoadFileNames(string folder)
    {
        return Resources.LoadAll<TextAsset>(folder).Select(x => x.name);
    }
}
