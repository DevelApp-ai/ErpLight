namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the contact mechanism rules (TDS v3.0 section 6.6).</summary>
public sealed class ContactMechanismTests
{
    [Fact]
    public void ValidateFormat_EmailAcceptsPlainAddress()
    {
        // Act
        var decision = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Email, "lars@example.org");

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidateFormat_RejectsMalformedEmail()
    {
        // Act
        var decision = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Email, "not-an-email");

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("not a valid email address", decision.Reason);
    }

    [Fact]
    public void ValidateFormat_PhoneAcceptsInternationalNumber()
    {
        // Act
        var decision = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Phone, "+45 12 34 56 78");

        // Assert
        Assert.True(decision.Allowed);
    }

    [Fact]
    public void ValidateFormat_RejectsNonNumericPhone()
    {
        // Act
        var decision = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Phone, "call me maybe");

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("not a valid phone number", decision.Reason);
    }

    [Fact]
    public void ValidateFormat_AddressAndSocialOnlyRequireValue()
    {
        // Act: free-form types carry no base pattern.
        var address = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Address, "Main Street 1, Aarhus");
        var social = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Social, "@acme");
        var box = ContactMechanisms.ValidateFormat(ContactMechanismTypes.PostalBox, "Box 42");

        // Assert
        Assert.True(address.Allowed);
        Assert.True(social.Allowed);
        Assert.True(box.Allowed);
    }

    [Fact]
    public void ValidateFormat_RejectsBlankValueForAnyType()
    {
        // Act
        var decision = ContactMechanisms.ValidateFormat(ContactMechanismTypes.Address, "  ");

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("must not be blank", decision.Reason);
    }

    [Fact]
    public void ValidateFormat_OverlayTypeCarriesNoBasePattern()
    {
        // Act: a Health Care overlay type (provider secure messaging) only needs a value.
        var decision = ContactMechanisms.ValidateFormat("provider-secure-messaging", "silo://dm/1234");

        // Assert
        Assert.True(decision.Allowed);
    }

    [Fact]
    public void ValidatePrimaries_AllowsOnePrimaryPerType()
    {
        // Arrange: one primary email and one primary phone.
        var mechanisms = new[]
        {
            new ContactMechanism(ContactMechanismTypes.Email, "lars@example.org", IsPrimary: true),
            new ContactMechanism(ContactMechanismTypes.Email, "lars@other.org"),
            new ContactMechanism(ContactMechanismTypes.Phone, "+45 12 34 56 78", IsPrimary: true)
        };

        // Act
        var decision = ContactMechanisms.ValidatePrimaries(mechanisms);

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidatePrimaries_RefusesTwoPrimaryEmails()
    {
        // Arrange
        var mechanisms = new[]
        {
            new ContactMechanism(ContactMechanismTypes.Email, "lars@example.org", IsPrimary: true),
            new ContactMechanism(ContactMechanismTypes.Email, "lars@other.org", IsPrimary: true)
        };

        // Act
        var decision = ContactMechanisms.ValidatePrimaries(mechanisms);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("primary", decision.Reason);
        Assert.Contains(ContactMechanismTypes.Email, decision.Reason);
    }

    [Fact]
    public void ChannelConsent_TracksConsentBasis()
    {
        // Act
        var optedIn = new ChannelConsent(Basis: "opt-in", GrantedOn: new DateOnly(2026, 12, 1), Source: "signup-form");
        var withdrawn = new ChannelConsent();

        // Assert
        Assert.True(optedIn.HasConsent);
        Assert.Equal("opt-in", optedIn.Basis);
        Assert.False(withdrawn.HasConsent);
    }

    [Fact]
    public void ContactMechanism_CarriesConsentAndPrimaryFlag()
    {
        // Arrange
        var mechanism = new ContactMechanism(
            ContactMechanismTypes.Email, "lars@example.org", IsPrimary: true,
            Consent: new ChannelConsent(Basis: "legitimate-interest"));

        // Act & Assert
        Assert.True(mechanism.IsPrimary);
        Assert.True(mechanism.Consent.HasConsent);
    }
}
