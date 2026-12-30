using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace STS2Mobile.Patches;

internal static class InvariantPluralPatches
{
    internal static void Apply(Harmony harmony)
    {
        // Invariant globalization accepts named cultures on Android CoreCLR,
        // but all their ISO properties come from the invariant culture.
        if (CultureInfo.GetCultureInfo("en").TwoLetterISOLanguageName != "iv") return;

        var assembly = Assembly.Load("SmartFormat");
        var formatter = assembly.GetType("SmartFormat.Extensions.PluralLocalizationFormatter", throwOnError: true);
        var info = assembly.GetType("SmartFormat.Core.Extensions.IFormattingInfo", throwOnError: true);
        var target = formatter.GetMethod("GetPluralRule", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly,
            null, [info], null) ?? throw new MissingMethodException(formatter.FullName, "GetPluralRule");
        harmony.Patch(target, transpiler: new HarmonyMethod(typeof(InvariantPluralPatches), nameof(ResolveLanguage)));
    }

    // SmartFormat 3.3 reads the ISO code on both the explicit plural(locale)
    // and provider paths. Keep its culture selection and custom rule branch.
    private static IEnumerable<CodeInstruction> ResolveLanguage(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(typeof(CultureInfo), nameof(CultureInfo.TwoLetterISOLanguageName));
        var resolve = AccessTools.DeclaredMethod(typeof(InvariantPluralPatches), nameof(PluralLanguage));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(getter))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = resolve;
            }
            yield return instruction;
        }
    }

    private static string PluralLanguage(CultureInfo culture)
    {
        string iso = culture.TwoLetterISOLanguageName;
        if (iso != "iv") return iso;

        // CoreCLR normalizes the primary subtag to lower case. Match game
        // locales without allocating substrings for regional/script variants.
        string name = culture.Name;
        int end = name.AsSpan().IndexOfAny('-', '_');
        var language = end < 0 ? name.AsSpan() : name.AsSpan(0, end);
        return language switch
        {
            "" => iso,
            "ar" or "ara" => "ar",
            "de" or "deu" => "de",
            "en" or "eng" => "en",
            "es" or "esp" or "spa" => "es",
            "fr" or "fra" => "fr",
            "it" or "ita" => "it",
            "ja" or "jpn" => "ja",
            "ko" or "kor" => "ko",
            "pl" or "pol" => "pl",
            "pt" or "ptb" or "por" => "pt",
            "ru" or "rus" => "ru",
            "th" or "tha" => "th",
            "tr" or "tur" => "tr",
            "zh" or "zhs" or "zht" or "zho" => "zh",
            _ => end < 0 ? name : name[..end],
        };
    }
}
