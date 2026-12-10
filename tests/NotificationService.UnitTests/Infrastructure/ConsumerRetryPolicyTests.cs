using System.Text;
using BuildingBlocks.Contracts.Messaging;
using FluentAssertions;
using NotificationService.Infrastructure.Messaging;

namespace NotificationService.UnitTests.Infrastructure;

public sealed class ConsumerRetryPolicyTests
{
    [Fact]
    public void EvaluateFailure_Attempt1WithoutHeader_ShouldRetryWithCount1()
    {
        var decision = ConsumerRetryPolicy.EvaluateFailure(headers: null, maxAttempts: 3);

        decision.ShouldRetry.Should().BeTrue();
        decision.AttemptNumber.Should().Be(1);
        decision.NextRetryCount.Should().Be(1);
    }

    [Fact]
    public void EvaluateFailure_Attempt2WithRetryCount1_ShouldRetryWithCount2()
    {
        var headers = new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = 1
        };

        var decision = ConsumerRetryPolicy.EvaluateFailure(headers, maxAttempts: 3);

        decision.ShouldRetry.Should().BeTrue();
        decision.AttemptNumber.Should().Be(2);
        decision.NextRetryCount.Should().Be(2);
    }

    [Fact]
    public void EvaluateFailure_Attempt3WithRetryCount2_ShouldSendToDlq()
    {
        var headers = new Dictionary<string, object?>
        {
            [RabbitMqConstants.RetryCountHeader] = 2
        };

        var decision = ConsumerRetryPolicy.EvaluateFailure(headers, maxAttempts: 3);

        decision.ShouldRetry.Should().BeFalse();
        decision.AttemptNumber.Should().Be(3);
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
