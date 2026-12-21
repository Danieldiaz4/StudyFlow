using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class HapticServiceTests
{
    private readonly FakeHapticFeedback _feedback = new();
    private readonly HapticService _service;

    public HapticServiceTests() => _service = new HapticService(_feedback, NullLogger<HapticService>.Instance);

    [Theory]
    [InlineData(HapticKind.Click, HapticFeedbackType.Click)]
    [InlineData(HapticKind.LongPress, HapticFeedbackType.LongPress)]
    public void Perform_Supported_MapsKindToFeedbackType(HapticKind kind, HapticFeedbackType expected)
    {
        _service.Perform(kind);

        Assert.Equal([expected], _feedback.Performed);
    }

    [Fact]
    public void Perform_FeedbackThrows_DoesNotThrow()
    {
        _feedback.Error = new FeatureNotSupportedException();

        var error = Record.Exception(() => _service.Perform(HapticKind.LongPress));

        Assert.Null(error);
    }
}
