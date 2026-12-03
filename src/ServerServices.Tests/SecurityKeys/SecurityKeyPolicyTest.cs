using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Fido2NetLib;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T442: <c>authentication:securityKey:*</c>. Defaults that are safe, every malformed value a startup problem, and
/// the one combination that would silently trust an unverified model id refused: a non-empty allowedAaguids needs
/// attestation=direct and a FIDO metadata blob that loads, verifies and lists every allowed AAGUID.
/// </summary>
[TestSubject(typeof(SecurityKeyPolicy))]
public class SecurityKeyPolicyTest
{
    private static readonly Guid Listed = Guid.Parse("ee882879-721c-4913-9775-3dfcce97072a");

    private static SecurityKeyPolicy Policy(params (string Key, string? Value)[] settings)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (key, value) in settings) values[key] = value;
        return SecurityKeyPolicy.From(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    private static ISecurityKeyMetadataService Metadata(bool loaded, params Guid[] entries)
    {
        var metadata = Substitute.For<ISecurityKeyMetadataService>();
        metadata.Load().Returns(new SecurityKeyMetadataStatus(loaded, loaded ? null : "the blob did not verify",
            entries.Length, loaded ? 1 : null, null));
        foreach (var entry in entries)
            metadata.Find(entry).Returns(new MetadataBLOBPayloadEntry { AaGuid = entry });
        return metadata;
    }

    private static (string, string?)[] Strict(string? aaguids = null) =>
    [
        (SecurityKeyPolicy.AllowedAaguidsKey, aaguids ?? Listed.ToString()),
        (SecurityKeyPolicy.AttestationKey, "direct"),
        (SecurityKeyPolicy.MetadataPathKey, "/etc/netrisk/mds.jwt")
    ];

    [Fact]
    public void TheDefaultsAreTheSafeOnes()
    {
        var policy = Policy();

        Assert.True(policy.Enabled);
        Assert.True(policy.DeviceBoundOnly);
        Assert.Empty(policy.AllowedAaguids);
        Assert.False(policy.RequiresVerifiedAttestation);
        Assert.Equal(EnrolmentProofMode.Password, policy.EnrolmentProof);
        Assert.Equal(60, policy.EnrolmentCodeMinutes);
        Assert.Empty(policy.Validate());
        Assert.Empty(SecurityKeyStartupCheck.Validate(policy, Metadata(false)));
    }

    [Fact]
    public void EveryValueIsRead()
    {
        var policy = Policy(
            (SecurityKeyPolicy.EnabledKey, "false"), (SecurityKeyPolicy.DeviceBoundOnlyKey, "False"),
            (SecurityKeyPolicy.EnrolmentProofKey, "CODE"), (SecurityKeyPolicy.EnrolmentCodeMinutesKey, "15"),
            (SecurityKeyPolicy.AllowedRedirectUrisKey, "https://a.example/cb; https://b.example/cb"));

        Assert.False(policy.Enabled);
        Assert.False(policy.DeviceBoundOnly);
        Assert.Equal(EnrolmentProofMode.Code, policy.EnrolmentProof);
        Assert.Equal(15, policy.EnrolmentCodeMinutes);
        Assert.Equal(["https://a.example/cb", "https://b.example/cb"], policy.AllowedRedirectUris);
    }

    [Theory]
    [InlineData(SecurityKeyPolicy.EnabledKey, "maybe")]
    [InlineData(SecurityKeyPolicy.DeviceBoundOnlyKey, "1")]
    [InlineData(SecurityKeyPolicy.EnrolmentProofKey, "pin")]
    [InlineData(SecurityKeyPolicy.EnrolmentCodeMinutesKey, "an hour")]
    [InlineData(SecurityKeyPolicy.AllowedAaguidsKey, "not-a-guid")]
    [InlineData(SecurityKeyPolicy.AllowedAaguidsKey, "00000000-0000-0000-0000-000000000000")]
    public void AMalformedValueIsAStartupProblem(string key, string value)
    {
        var policy = Policy((key, value));

        Assert.Contains(policy.Validate(), problem => problem.StartsWith(key, StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() =>
            SecurityKeyStartupCheck.EnsureValid(policy, Metadata(true), Serilog.Core.Logger.None));
    }

    [Theory]
    [InlineData("1", 5)]
    [InlineData("4", 5)]
    [InlineData("1441", 1440)]
    public void AnOutOfRangeLifetimeIsClampedWithAWarning(string configured, int expected)
    {
        var policy = Policy((SecurityKeyPolicy.EnrolmentCodeMinutesKey, configured));

        Assert.Equal(expected, policy.EnrolmentCodeMinutes);
        Assert.Single(policy.Warnings);
        Assert.Empty(policy.Validate());
    }

    [Fact]
    public void AnAllowListWithoutDirectAttestationIsRefused()
    {
        var policy = Policy((SecurityKeyPolicy.AllowedAaguidsKey, Listed.ToString()),
            (SecurityKeyPolicy.AttestationKey, "none"), (SecurityKeyPolicy.MetadataPathKey, "/etc/netrisk/mds.jwt"));

        Assert.Contains(policy.Validate(), e => e.Contains(SecurityKeyPolicy.AttestationKey));
    }

    [Fact]
    public void AnAllowListWithoutMetadataIsRefused()
    {
        var policy = Policy((SecurityKeyPolicy.AllowedAaguidsKey, Listed.ToString()),
            (SecurityKeyPolicy.AttestationKey, "direct"));

        Assert.Contains(policy.Validate(), e => e.Contains(SecurityKeyPolicy.MetadataPathKey));
    }

    [Fact]
    public void AnAllowListIsRefusedWhenTheBlobDoesNotLoad()
    {
        var errors = SecurityKeyStartupCheck.Validate(Policy(Strict()), Metadata(false));

        Assert.Contains("the blob did not verify", errors);
    }

    [Fact]
    public void AnAllowedModelTheBlobDoesNotListIsRefused()
    {
        var other = Guid.NewGuid();

        var errors = SecurityKeyStartupCheck.Validate(Policy(Strict($"{Listed},{other}")), Metadata(true, Listed));

        Assert.Contains(errors, e => e.Contains(other.ToString()));
        Assert.DoesNotContain(errors, e => e.Contains(Listed.ToString()));
    }

    [Fact]
    public void TheConsistentStrictPolicyStarts()
    {
        var policy = Policy(Strict());

        Assert.True(policy.RequiresVerifiedAttestation);
        Assert.Equal([Listed], policy.AllowedAaguids);
        SecurityKeyStartupCheck.EnsureValid(policy, Metadata(true, Listed), Serilog.Core.Logger.None);
    }

    [Fact]
    public void TheStartupRefusalNamesEveryProblem()
    {
        var policy = Policy((SecurityKeyPolicy.AllowedAaguidsKey, Listed.ToString()),
            (SecurityKeyPolicy.EnrolmentProofKey, "pin"));

        var refused = Assert.Throws<InvalidOperationException>(() =>
            SecurityKeyStartupCheck.EnsureValid(policy, Metadata(true, Listed), Serilog.Core.Logger.None));

        Assert.Contains(SecurityKeyPolicy.AttestationKey, refused.Message);
        Assert.Contains(SecurityKeyPolicy.MetadataPathKey, refused.Message);
        Assert.Contains(SecurityKeyPolicy.EnrolmentProofKey, refused.Message);
    }
}
