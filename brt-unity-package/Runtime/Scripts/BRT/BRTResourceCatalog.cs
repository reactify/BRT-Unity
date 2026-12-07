using System;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>What a SOFA file is used as.</summary>
public enum BRTResourceType
{
    HRTF,
    /// <summary>Near-field compensation filters.</summary>
    NFC,
    BRIR,
    Directivity,
    /// <summary>Filters for both ears' signals, such as the bundled ear muff filter. Not used by the package yet.</summary>
    BinauralFilter
}

/// <summary>
/// Reads the sample rate in SOFA file names. Files whose names differ only in the rate
/// ("Foo_44100Hz", "Foo_48000Hz") are versions of the same data; configurations select one and
/// use the version for the output rate (see BRT.ResourceSelection and BRT.BRTSystem.PlanResource).
/// The files themselves are BRT.SofaFile assets, listed in the editor by BRT.SofaLibrary.
/// </summary>
public static class BRTResourceCatalog
{
    // A trailing sample rate in a file name: _44100Hz, _48000Hz, _44100, _44.1Khz, _48Khz, _96Khz
    private static readonly Regex SampleRateSuffix = new(
        @"^(?<stem>.+)_(?<value>\d+(?:\.\d+)?)(?<kilo>k)?(?:hz)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A file's name without the sample rate and ".sofa": "Foo" for "Foo_48000Hz.sofa".</summary>
    public static string GroupName(string file) => SplitSampleRate(file).stem;

    /// <summary>
    /// The oldest configurations stored an index into the alphabetical list of the package's
    /// files of a type. Returns the file name at that index, or null. Only the editor can tell.
    /// </summary>
    public static string FileFromLegacyIndex(BRTResourceType type, int index)
    {
#if UNITY_EDITOR
        var files = BRT.SofaLibrary.OldIndexedNames(type);
        return index >= 0 && index < files.Length ? files[index] : null;
#else
        return null;
#endif
    }

    /// <summary>
    /// Splits "Foo_48000Hz.sofa" (or "Foo_48000Hz") into ("Foo", 48000). Returns rate 0 if the
    /// name carries no sample rate. This only reads the name; it says nothing about the file's contents.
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
}
