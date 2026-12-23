#if STS2_TARGET_1110 || STS2_TARGET_1130
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;

internal static class PreviewTests
{
    private static T Identity<T>() where T : class
    {
        var instance = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(instance);
        return instance;
    }

    private static void Observer() { }

    internal static void Run()
    {
        var compat = new Harmony("test.preview");
        var mod = new Harmony("test.other-upgrade");
        try
        {
            CardSelectionPolicy.Snapshot(compat);
            CardSelectionPreview.Install(compat);
            var a = Identity<StrikeIronclad>();
            var b = Identity<StrikeIronclad>();
            var holder = Identity<NGridCardHolder>();
            var copy = AccessTools.FieldRefAccess<NGridCardHolder, CardModel>("_upgradedCard");
            var showing = AccessTools.FieldRefAccess<NGridCardHolder, bool>("_isPreviewingUpgrade");
            var deck = new CardSelectionPreview.Candidates([a], null);
            var rolled = new CardCreationResult(a);
            var reward = new CardSelectionPreview.Candidates(null, [rolled]);
            copy(holder) = b;
            if (CardSelectionPreview.TryDefer(holder, b, deck) || copy(holder) != b ||
                !CardSelectionPreview.TryDefer(holder, a, deck) || copy(holder) != null ||
                !CardSelectionPreview.Take(holder, a) || CardSelectionPreview.Take(holder, a))
                throw new Exception("An unrelated card was changed or the preview was not single-use");
            rolled.ModifyCard(b);
            if (CardSelectionPreview.TryDefer(holder, a, reward) || !CardSelectionPreview.TryDefer(holder, b, reward) ||
                CardSelectionPreview.Take(holder, a) || CardSelectionPreview.Take(holder, b))
                throw new Exception("Reassignment or reward replacement leaked the previous model");
            showing(holder) = true;
            if (CardSelectionPreview.TryDefer(holder, a, deck)) throw new Exception("Visible preview was deferred");
            showing(holder) = false;
            mod.Patch(AccessTools.DeclaredMethod(typeof(StrikeIronclad), "OnUpgrade"),
                prefix: new HarmonyMethod(typeof(PreviewTests), nameof(Observer)));
            CardSelectionPolicy.Snapshot(compat);
            if (CardSelectionPreview.TryDefer(holder, a, deck)) throw new Exception("Modded upgrade timing changed");
            Console.WriteLine("PASS: reassign, modified rewards, eager preview and third-party upgrade ownership");
        }
        finally
        {
            mod.UnpatchAll(mod.Id);
            compat.UnpatchAll(compat.Id);
            CardSelectionPolicy.Snapshot(compat);
        }
    }
}
#endif
