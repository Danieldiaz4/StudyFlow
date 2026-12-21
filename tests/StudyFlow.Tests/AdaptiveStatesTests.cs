using StudyFlow.Helpers;

namespace StudyFlow.Tests;

/// <summary>
/// Regresión de la fase 7: un AdaptiveTrigger compartido por un Style solo respondía en el primer elemento, así que
/// ExpandedOnly/NarrowOnly fallaban en el resto. Cada copia debe llevar disparadores propios con los mismos umbrales.
/// </summary>
public sealed class AdaptiveStatesTests
{
    [Fact]
    public void CloneWithOwnTriggers_SharedTemplate_EachCopyHasItsOwnTriggerWithSameThreshold()
    {
        var state = new VisualState { Name = "Expanded" };
        state.StateTriggers.Add(new AdaptiveTrigger { MinWindowWidth = 1008 });
        var group = new VisualStateGroup { Name = "WidthStates" };
        group.States.Add(state);
        var template = new VisualStateGroupList { group };

        var first = AdaptiveStates.CloneWithOwnTriggers(template);
        var second = AdaptiveStates.CloneWithOwnTriggers(template);

        var firstTrigger = Assert.IsType<AdaptiveTrigger>(Assert.Single(first[0].States[0].StateTriggers));
        var secondTrigger = Assert.IsType<AdaptiveTrigger>(Assert.Single(second[0].States[0].StateTriggers));
        Assert.NotSame(firstTrigger, secondTrigger);
        Assert.NotSame(state.StateTriggers[0], firstTrigger);
        Assert.Equal(1008, firstTrigger.MinWindowWidth);
        Assert.Equal("Expanded", first[0].States[0].Name);
    }
}
