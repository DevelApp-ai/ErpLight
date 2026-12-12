namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the contract and obligation rules (TDS v3.0 section 6.9).</summary>
public sealed class ContractsTests
{
    private static readonly Guid ContractId = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid PartyRef = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private static Contract Framework(bool autoRenew = false, int? notice = null, DateOnly? validTo = null)
    {
        return new Contract(ContractId, PartyRef, "terms/framework.json",
            new DateOnly(2026, 1, 1), validTo, autoRenew, notice);
    }

    [Fact]
    public void IsExpired_FollowsValidityPeriod()
    {
        // Act
        var expired = Contracts.IsExpired(Framework(validTo: Dec31), new DateOnly(2027, 1, 1));
        var lastDay = Contracts.IsExpired(Framework(validTo: Dec31), Dec31);
        var openEnded = Contracts.IsExpired(Framework(), new DateOnly(2030, 1, 1));

        // Assert: expiry is exclusive of the last day; open-ended never expires.
        Assert.True(expired);
        Assert.False(lastDay);
        Assert.False(openEnded);
    }

    [Fact]
    public void DaysUntilExpiry_CountsRemainingDays()
    {
        // Act
        var days = Contracts.DaysUntilExpiry(Framework(validTo: Dec31), new DateOnly(2026, 12, 1));

        // Assert
        Assert.Equal(30, days);
    }

    [Fact]
    public void DaysUntilExpiry_NullForOpenEnded()
    {
        // Act
        var days = Contracts.DaysUntilExpiry(Framework(), Dec31);

        // Assert
        Assert.Null(days);
    }

    [Fact]
    public void ValidateActiveOperation_RefusesExpiredContract()
    {
        // Arrange
        var contract = Framework(validTo: Dec31);

        // Act
        var decision = Contracts.ValidateActiveOperation(contract, new DateOnly(2027, 1, 2));

        // Assert: the blocked transition names the expiry date.
        Assert.False(decision.Allowed);
        Assert.Contains("2026-12-31", decision.Reason);
        Assert.Contains("blocked", decision.Reason);
    }

    [Fact]
    public void ValidateActiveOperation_AllowsActiveContract()
    {
        // Act
        var decision = Contracts.ValidateActiveOperation(Framework(validTo: Dec31), Dec31);

        // Assert: the last valid day is still an active operation.
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void EvaluateRenewal_AllowsInsideNoticeWindow()
    {
        // Arrange: 16 days before expiry, notice window of 30 days (opens Dec 1).
        var contract = Framework(autoRenew: true, notice: 30, validTo: Dec31);

        // Act
        var decision = Contracts.EvaluateRenewal(contract, new DateOnly(2026, 12, 15));

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void EvaluateRenewal_RefusesBeforeNoticeWindowOpens()
    {
        // Arrange: 100 days before expiry, notice window of 30 days.
        var contract = Framework(autoRenew: true, notice: 30, validTo: Dec31);

        // Act
        var decision = Contracts.EvaluateRenewal(contract, new DateOnly(2026, 9, 22));

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("notice window opens", decision.Reason);
    }

    [Fact]
    public void EvaluateRenewal_RefusesNonRenewingContract()
    {
        // Act
        var decision = Contracts.EvaluateRenewal(Framework(validTo: Dec31), Dec31);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("does not renew automatically", decision.Reason);
    }

    [Fact]
    public void EvaluateRenewal_RefusesOpenEndedContract()
    {
        // Act
        var decision = Contracts.EvaluateRenewal(Framework(autoRenew: true), Dec31);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("open-ended", decision.Reason);
    }

    [Fact]
    public void EvaluateRenewal_RefusesAfterExpiry()
    {
        // Arrange
        var contract = Framework(autoRenew: true, notice: 30, validTo: Dec31);

        // Act
        var decision = Contracts.EvaluateRenewal(contract, new DateOnly(2027, 1, 2));

        // Assert: past expiry the renewal needs a human decision.
        Assert.False(decision.Allowed);
        Assert.Contains("needs a human decision", decision.Reason);
    }

    [Fact]
    public void FindDueObligations_ReturnsDueTodayAndOverdue()
    {
        // Arrange
        var obligations = new[]
        {
            new Obligation(ContractId, "sla-report", DueOn: new DateOnly(2026, 11, 30)),
            new Obligation(ContractId, "audit-notice", DueOn: Dec31),
            new Obligation(ContractId, "future-payment", DueOn: new DateOnly(2027, 6, 30))
        };

        // Act
        var due = Contracts.FindDueObligations(obligations, Dec31);

        // Assert: overdue and due-today included, future excluded.
        Assert.Equal(2, due.Count);
        Assert.Contains(due, o => o.ObligationType == "sla-report");
        Assert.Contains(due, o => o.ObligationType == "audit-notice");
    }

    [Fact]
    public void FindDueObligations_SkipsClosedObligations()
    {
        // Arrange
        var obligations = new[]
        {
            new Obligation(ContractId, "sla-report", DueOn: new DateOnly(2026, 11, 30), Status: "closed"),
            new Obligation(ContractId, "audit-notice", DueOn: Dec31, Status: "closed")
        };

        // Act
        var due = Contracts.FindDueObligations(obligations, Dec31);

        // Assert
        Assert.Empty(due);
    }
}
