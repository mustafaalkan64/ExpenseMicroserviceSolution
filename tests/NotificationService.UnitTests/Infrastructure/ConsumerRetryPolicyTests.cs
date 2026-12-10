using System.Text;
using BuildingBlocks.Contracts.Messaging;
using FluentAssertions;
using NotificationService.Infrastructure.Messaging;

namespace NotificationService.UnitTests.Infrastructure;

public sealed class ConsumerRetryPolicyTests
{
    [Fact]
    public void EvaluateFailure_Attempt1WithoutHeader_ShouldRetryWith2sBackoffOnTier1Queue()
    {
        var decision = ConsumerRetryPolicy.EvaluateFailure(headers: null, maxAttempts: 3, baseDelayMs: 2_000, maxDelayMs: 60_000);

        decision.ShouldRetry.Should().BeTrue();
        decision.AttemptNumber.Should().Be(1);
        decision.NextRetryCount.Should().Be(1);
        decision.DelayMs.Should().Be(2_000);
        decision.RetryQueueName.Should().Be("notification.expense.events.retry.1");
    }

    [Fact]
    public void EvaluateFailure_Attempt2WithRetryCount1_ShouldRetryWith4sBackoffOnTier2Queue()
    {
        var headers = new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = 1
        };

        var decision = ConsumerRetryPolicy.EvaluateFailure(headers, maxAttempts: 3, baseDelayMs: 2_000, maxDelayMs: 60_000);

        decision.ShouldRetry.Should().BeTrue();
        decision.AttemptNumber.Should().Be(2);
        decision.NextRetryCount.Should().Be(2);
        decision.DelayMs.Should().Be(4_000);
        decision.RetryQueueName.Should().Be("notification.expense.events.retry.2");
    }

    [Fact]
    public void EvaluateFailure_Attempt3WithRetryCount2_ShouldSendToDlq()
    {
        var headers = new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = 2
        };

        var decision = ConsumerRetryPolicy.EvaluateFailure(headers, maxAttempts: 3, baseDelayMs: 2_000, maxDelayMs: 60_000);

        decision.ShouldRetry.Should().BeFalse();
        decision.AttemptNumber.Should().Be(3);
        decision.DelayMs.Should().Be(0);
        decision.RetryQueueName.Should().BeNull();
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    [InlineData(1, 2_000)]
    [InlineData(2, 4_000)]
    [InlineData(3, 8_000)]
    [InlineData(4, 16_000)]
    [InlineData(5, 32_000)]
    [InlineData(6, 60_000)]
    [InlineData(50, 60_000)]
    public void CalculateExponentialBackoffMs_ShouldDoublePerRetryAndRespectCapWithoutOverflow(int retryNumber, int expectedDelayMs)
    {
        var actual = ConsumerRetryPolicy.CalculateExponentialBackoffMs(retryNumber, baseDelayMs: 2_000, maxDelayMs: 60_000);

        actual.Should().Be(expectedDelayMs);
    }

    [Fact]
    public void GetRetryCount_ShouldParseByteArrayLongAndStringHeadersSafely()
    {
        ConsumerRetryPolicy.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = Encoding.UTF8.GetBytes("2")
        }).Should().Be(2);

        ConsumerRetryPolicy.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = 2L
        }).Should().Be(2);

        ConsumerRetryPolicy.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = "invalid"
        }).Should().Be(0);
    }
}
