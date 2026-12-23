#if STS2_TARGET_1110 || STS2_TARGET_1130
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;
using STS2Mobile.Patches;

internal static class RewardWarmTests
{
    internal static void Run()
    {
        // An already populated reward can be mutated in place by a newly
        // claimed relic. Re-read the final result, not the original offer.
        var initial = (CardModel)RuntimeHelpers.GetUninitializedObject(typeof(StrikeIronclad));
        var modified = (CardModel)RuntimeHelpers.GetUninitializedObject(typeof(StrikeIronclad));
        var options = new List<CardCreationResult>();
        if (RewardDisplayWarmup.ExistingOption(options, 0) != null)
            throw new Exception("Unpopulated card reward produced a speculative model");
        options.Add(new CardCreationResult(initial));
        if (!ReferenceEquals(RewardDisplayWarmup.ExistingOption(options, 0), initial))
            throw new Exception("Stock offer did not use its original card");
        options[0].ModifyCard(modified);
        if (!ReferenceEquals(RewardDisplayWarmup.ExistingOption(options, 0), modified))
            throw new Exception("Reward preparation ignored a relic replacement");
        options[0] = new ExternalResult(modified);
        if (RewardDisplayWarmup.ExistingOption(options, 0) != null)
            throw new Exception("Non-stock reward result used for early display");

        var lower = Identity();
        var virgin = Identity();
        var next = Identity();
        var free = new List<NCard> { lower, virgin, next };
        try
        {
            using var slot = new RewardDisplayWarmup.FreeSlot(free, 1);
            if (free.Count != 2 || free[^1] != next || free[0] != lower)
                throw new Exception("A parented card could be rented during Ready");
            throw new OperationCanceledException();
        }
        catch (OperationCanceledException) { }
        if (free.Count != 3 || free[0] != lower || free[1] != virgin || free[2] != next)
            throw new Exception("Interrupted preparation lost pool order or ownership");
        using (new RewardDisplayWarmup.FreeSlot(free, 2))
        {
            // A nested consumer drains the other two free nodes before exit.
            free.Clear();
        }
        if (free.Count != 1 || free[0] != next) throw new Exception("Reentrant rental stranded the warm card");
    }

    private static NCard Identity()
    {
        var card = (NCard)RuntimeHelpers.GetUninitializedObject(typeof(NCard));
        GC.SuppressFinalize(card);
        return card;
    }

    private sealed class ExternalResult(CardModel card) : CardCreationResult(card) { }
}
#endif
