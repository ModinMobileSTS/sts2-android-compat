using System;

namespace STS2Mobile.Patches;

internal static class PreloadLocalization
{
    internal static bool IsChinese(string language) =>
        !string.IsNullOrWhiteSpace(language) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    internal static string Select(string language, string chinese, string english) =>
        IsChinese(language) ? chinese : english;
}
