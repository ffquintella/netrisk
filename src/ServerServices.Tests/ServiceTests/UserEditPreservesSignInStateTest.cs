using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Mapster;
using Model.DTO;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// S60 T431, threat case 12: the user edits (<c>PUT /Users/{id}</c> and <c>PUT /Users/{id}/with-permissions</c>) cannot
/// change an account's sign-in method, its enrolment flag, or the date that revokes its sessions. A body that tries is
/// mapped as the controllers map it, and saved through both service paths; the row keeps its values. Those values are
/// still returned to a client, read-only.
/// </summary>
[TestSubject(typeof(UsersService))]
public class UserEditPreservesSignInStateTest : InMemoryServiceTestBase
{
    private const int KeyUserId = 1, PasswordUserId = 2;
    private static readonly DateTime LastChange = new(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);

    private readonly IUsersService _users;

    public UserEditPreservesSignInStateTest()
    {
        _users = GetService<IUsersService>();
        Seed(ctx =>
        {
            ctx.Permissions.Add(new Permission { Id = 1, Key = "riskmanagement", Name = "r", Description = "r", Order = 1 });
            ctx.Users.Add(Row(KeyUserId, "kay", SignInMethod.SecurityKey, enrolmentRequired: false));
            ctx.Users.Add(Row(PasswordUserId, "pat", SignInMethod.Password, enrolmentRequired: true));
        });
    }

    private static User Row(int id, string login, SignInMethod method, bool enrolmentRequired) => new()
    {
        Value = id, Login = login, Name = login, Email = $"{login}@x.test", Type = "local", Enabled = true, Lang = "en",
        Password = Encoding.UTF8.GetBytes("hash"), Salt = "s", SignInMethod = method,
        SecurityKeyEnrolmentRequired = enrolmentRequired, LastPasswordChangeDate = LastChange
    };

    /// <summary>The body a client sends to flip everything, mapped exactly as the controllers map it.</summary>
    private static User HostileEdit(int id, string login, SignInMethod method, bool enrolmentRequired)
    {
        var dto = new UserDto
        {
            Id = id, UserName = login, Name = login + " renamed", Email = $"{login}@x.test", Type = "local", Lang = "en",
            Enabled = true, SignInMethod = method, SecurityKeyEnrolmentRequired = enrolmentRequired
        };
        var edit = dto.Adapt<User>();
        edit.Password = Encoding.UTF8.GetBytes("hash");
        edit.Salt = "s";
        return edit;
    }

    private User Stored(int id)
    {
        using var db = OpenContext();
        return db.Users.Single(u => u.Value == id);
    }

    [Fact]
    public void TheMappingFromTheBodyIgnoresTheThreeColumns()
    {
        var mapped = new UserDto
        {
            Id = 9, UserName = "x", Name = "x", SignInMethod = SignInMethod.SecurityKey, SecurityKeyEnrolmentRequired = true
        }.Adapt<User>();

        Assert.Equal(SignInMethod.Password, mapped.SignInMethod);
        Assert.False(mapped.SecurityKeyEnrolmentRequired);
        Assert.Equal(default, mapped.LastPasswordChangeDate);
    }

    /// <summary>So <c>POST /Users</c> always creates a Password account, and the reset link it mails names one.</summary>
    [Fact]
    public void AUserCreatedFromABodyIsAPasswordAccount()
    {
        var created = new UserDto
        {
            Id = 0, UserName = "new", Name = "New", Email = "n@x.test", Type = "local", Lang = "en",
            SignInMethod = SignInMethod.SecurityKey, SecurityKeyEnrolmentRequired = true
        }.Adapt<User>();

        Assert.Equal(SignInMethod.Password, created.SignInMethod);
        Assert.False(created.SecurityKeyEnrolmentRequired);
    }

    [Fact]
    public void SaveUserKeepsTheRowsSignInState()
    {
        _users.SaveUser(HostileEdit(KeyUserId, "kay", SignInMethod.Password, enrolmentRequired: true));
        _users.SaveUser(HostileEdit(PasswordUserId, "pat", SignInMethod.SecurityKey, enrolmentRequired: false));

        var key = Stored(KeyUserId);
        Assert.Equal(SignInMethod.SecurityKey, key.SignInMethod);
        Assert.False(key.SecurityKeyEnrolmentRequired);
        Assert.Equal(LastChange, key.LastPasswordChangeDate);
        Assert.Equal("kay renamed", key.Name); // the edit itself went through

        var password = Stored(PasswordUserId);
        Assert.Equal(SignInMethod.Password, password.SignInMethod);
        Assert.True(password.SecurityKeyEnrolmentRequired);
        Assert.Equal(LastChange, password.LastPasswordChangeDate);
    }

    [Fact]
    public async Task SaveUserWithPermissionsKeepsTheRowsSignInState()
    {
        var edit = HostileEdit(KeyUserId, "kay", SignInMethod.Password, enrolmentRequired: true);
        edit.LastPasswordChangeDate = DateTime.UtcNow.AddYears(1);

        await _users.SaveUserWithPermissionsAsync(edit, [1]);

        var key = Stored(KeyUserId);
        Assert.Equal(SignInMethod.SecurityKey, key.SignInMethod);
        Assert.False(key.SecurityKeyEnrolmentRequired);
        Assert.Equal(LastChange, key.LastPasswordChangeDate);
        Assert.Equal("kay renamed", key.Name);
    }

    /// <summary>Set directly on the entity (not through the mapping), as an internal caller could: still kept.</summary>
    [Fact]
    public void AnEditSetOnTheEntityIsKeptOutToo()
    {
        var edit = Stored(KeyUserId);
        edit.SignInMethod = SignInMethod.Password;
        edit.SecurityKeyEnrolmentRequired = true;
        edit.LastPasswordChangeDate = DateTime.UtcNow.AddYears(1);

        _users.SaveUser(edit);

        var key = Stored(KeyUserId);
        Assert.Equal(SignInMethod.SecurityKey, key.SignInMethod);
        Assert.False(key.SecurityKeyEnrolmentRequired);
        Assert.Equal(LastChange, key.LastPasswordChangeDate);
    }

    [Fact]
    public void AReturnedUserCarriesItsMethodAndFlag()
    {
        var dto = Stored(PasswordUserId).Adapt<UserDto>();

        Assert.Equal(SignInMethod.Password, dto.SignInMethod);
        Assert.True(dto.SecurityKeyEnrolmentRequired);
        Assert.Equal(PasswordUserId, dto.Id);
    }
}
