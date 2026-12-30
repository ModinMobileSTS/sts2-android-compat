using System.Collections;
using System.Globalization;
using HarmonyLib;
using STS2Mobile.Patches;

InvariantPluralPatches.Apply(new Harmony("tests.invariant-plural"));
var smart = Type.GetType("SmartFormat.Smart, SmartFormat", throwOnError: true);
var format = smart.GetMethod("Format", [typeof(IFormatProvider), typeof(string), typeof(object[])])
    .CreateDelegate<Func<IFormatProvider, string, object[], string>>();

void Check(IFormatProvider provider, int count, string pattern, string expected)
{
    var actual = format(provider, pattern, [count]);
    if (actual != expected)
        throw new InvalidOperationException($"{provider}: {pattern} for {count} gave '{actual}', expected '{expected}'");
}

var english = CultureInfo.GetCultureInfo("en");
const string cards = "Draw {0} {0:plural:card|cards}.";
const string forms = "{0:plural:one|few|many}";
Check(english, 1, cards, "Draw 1 card.");
Check(CultureInfo.GetCultureInfo("en-US"), 2, cards, "Draw 2 cards.");
Check(CultureInfo.InvariantCulture, 2, cards, "Draw 2 cards.");
Check(CultureInfo.GetCultureInfo("fil-PH"), 0, "{0:plural:one|other}", "one");
Check(CultureInfo.GetCultureInfo("ru-RU"), 21, forms, "one");
Check(CultureInfo.GetCultureInfo("pl-PL"), 21, forms, "many");
Check(CultureInfo.GetCultureInfo("ar"), 11, "{0:plural:zero|one|two|few|many|other}", "many");
Check(english, 22, "{0:plural(ru-RU):one|few|many}", "few");
Check(new RussianOverride(), 21, forms, "one");

// Custom rules outrank the provider culture, but not an explicit locale.
var rules = (IDictionary)smart.Assembly.GetType("SmartFormat.Utilities.PluralRules").GetProperty("IsoLangToDelegate").GetValue(null);
var custom = (IFormatProvider)Activator.CreateInstance(smart.Assembly.GetType("SmartFormat.Extensions.CustomPluralRuleProvider"), rules["zh"]);
Check(custom, 2, cards, "Draw 2 card.");
Check(custom, 2, "{0:plural(en):card|cards}", "cards");

if (AppContext.TryGetSwitch("System.Globalization.Invariant", out bool invariant) && invariant)
{
    Check(CultureInfo.GetCultureInfo("eng"), 2, cards, "Draw 2 cards.");
    Check(CultureInfo.GetCultureInfo("RUS_RU"), 12, forms, "many");
    Check(CultureInfo.GetCultureInfo("zhs"), 2, "{0:plural:first|second}", "first");
    Check(english, 21, "{0:plural(pol):one|few|many}", "many");
    if (english.TwoLetterISOLanguageName != "iv" || rules.Contains("iv"))
        throw new InvalidOperationException("Invariant globalization or the global plural table was changed");
}
Console.WriteLine($"PASS: SmartFormat plural rules (invariant={invariant})");

sealed class RussianOverride() : CultureInfo("en")
{
    public override string TwoLetterISOLanguageName => "ru";
}
