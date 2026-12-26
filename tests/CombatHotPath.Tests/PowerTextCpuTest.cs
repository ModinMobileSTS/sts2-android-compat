using System;
using System.Reflection;
using Godot;
using STS2Mobile.Patches;

namespace CombatHotPathTests;

internal static partial class Program
{
    private static void CheckPowerTextCpu(Assembly assembly)
    {
        var label = assembly.GetType("MegaCrit.Sts2.addons.mega_text.MegaRichTextLabel", true);
        var field = label.GetField("_textEffects", BindingFlags.Static | BindingFlags.NonPublic);
        Require(field is { IsInitOnly: true } && typeof(RichTextEffect[]).IsAssignableFrom(field.FieldType),
            "Stock effect instances are no longer shared by MegaRichTextLabel");
        foreach (var name in new[] { "Aqua", "Blue", "Gold", "Green", "Orange", "Pink", "Purple", "Red", "Yellow",
                     "Jitter", "Scramble", "FadeIn", "FlyIn", "ThinkyDots", "Sine", "AncientBanner" })
        {
            var type = assembly.GetType("MegaCrit.Sts2.Core.RichTextTags.RichText" + name);
            if (type == null && name is "Yellow" or "AncientBanner") continue;
            var color = name is "Aqua" or "Blue" or "Gold" or "Green" or "Orange" or "Pink" or "Purple" or "Red" or "Yellow";
            Require(type != null && PowerTextCpu.IsStaticColor(type) == color, $"Unexpected text clock decision for {name}");
        }
        Console.WriteLine("PASS: audited stock rich-text colors, conditional gold and animated tag IL.");
    }
}
