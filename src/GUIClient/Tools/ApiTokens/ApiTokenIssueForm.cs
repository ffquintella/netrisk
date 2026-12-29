using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClientServices.Interfaces;
using Model.Entities;
using Model.Findings;
using ReactiveUI;

namespace GUIClient.Tools.ApiTokens;

/// <summary>An entity a token may be bound to, as the issue dialog's picker lists it.</summary>
public sealed record ApiTokenEntityChoice(int Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A user a token may act as (administration only).</summary>
public sealed record ApiTokenOwnerChoice(int Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A permission key a chosen scope requires: always delegated, so locked on, with the scopes that need it.</summary>
public sealed record ApiTokenPermissionLine(string Key, string Name, string NeededBy, bool IsLocked);

/// <summary>
/// One scope the issue dialog offers. One the owner cannot use is shown disabled with the reason, not hidden (S77), and
/// cannot be selected.
/// </summary>
public sealed class ApiTokenScopeChoice : ReactiveObject
{
    private readonly Action _changed;
    private bool _isSelected;

    internal ApiTokenScopeChoice(ApiTokenScopeDefinition definition, string description, string? unavailableReason,
        Action changed)
    {
        Definition = definition;
        Description = description;
        UnavailableReason = unavailableReason;
        _changed = changed;
    }

    public ApiTokenScopeDefinition Definition { get; }

    public string Name => Definition.Name;

    public string Description { get; }

    public bool IsAvailable => UnavailableReason == null;

    public string? UnavailableReason { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var accepted = value && IsAvailable;
            if (accepted == _isSelected)
            {
                // A refused tick: say the value did not change, so a bound check box unticks itself.
                if (value != accepted) this.RaisePropertyChanged();
                return;
            }

            this.RaiseAndSetIfChanged(ref _isSelected, accepted);
            _changed();
        }
    }

    internal void Restore(bool selected) => _isSelected = selected && IsAvailable;
}

/// <summary>
/// The issue dialog's form (T592, S77 "Issue dialog"): the scopes the owner can use, the permissions they lock in, global
/// scope (only when delegable and unbound), the entity binding, the expiry within the policy's ceiling, what keeps Issue
/// disabled — each as a sentence — the "This token will be able to" preview, and the request it sends. Pure: the dialog's
/// view-model feeds it the catalogue and what the owner may delegate, and reloads the latter when the owner changes.
/// </summary>
public sealed class ApiTokenIssueForm : ReactiveObject
{
    /// <summary>The server's column width for a token name.</summary>
    public const int NameMaxLength = 255;

    private readonly Func<string, string> _localize;
    private readonly Func<DateTime> _today;
    private ApiTokenDelegable _delegable = new();
    private Dictionary<string, string> _permissionNames = new(StringComparer.Ordinal);
    private bool _loaded;

    private IReadOnlyList<ApiTokenScopeChoice> _scopes = [];
    private IReadOnlyList<ApiTokenPermissionLine> _permissions = [];
    private IReadOnlyList<string> _problems = [];
    private IReadOnlyList<string> _previewLines = [];
    private bool _isValid;
    private bool _isGlobalScopeOffered;
    private string? _name;
    private DateTime? _expiryDate;
    private bool _noBinding = true;
    private ApiTokenEntityChoice? _selectedEntity;
    private ApiTokenOwnerChoice? _selectedOwner;
    private bool _globalScope;
    private string? _ownerName;

    /// <param name="mode">Own issues for the signed-in user; All names the owner.</param>
    /// <param name="localize">The resource lookup; a missing key comes back as itself.</param>
    /// <param name="today">The local date the expiry is chosen against.</param>
    public ApiTokenIssueForm(ApiTokenListMode mode, Func<string, string> localize, Func<DateTime> today)
    {
        Mode = mode;
        _localize = localize ?? throw new ArgumentNullException(nameof(localize));
        _today = today ?? throw new ArgumentNullException(nameof(today));
        Recompute();
    }

    public ApiTokenListMode Mode { get; }

    public int MaxLifetimeDays { get; private set; } = ApiTokenPolicy.Default.MaxLifetimeDays;

    public int DefaultLifetimeDays { get; private set; } = ApiTokenPolicy.Default.DefaultLifetimeDays;

    public IReadOnlyList<ApiTokenScopeChoice> Scopes
    {
        get => _scopes;
        private set => this.RaiseAndSetIfChanged(ref _scopes, value);
    }

    public IReadOnlyList<ApiTokenPermissionLine> Permissions
    {
        get => _permissions;
        private set => this.RaiseAndSetIfChanged(ref _permissions, value);
    }

    /// <summary>What keeps Issue disabled, each a sentence; empty when the form may be sent.</summary>
    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set => this.RaiseAndSetIfChanged(ref _problems, value);
    }

    public string ProblemsText => string.Join(Environment.NewLine, _problems);

    public bool HasProblems => _problems.Count > 0;

    public IReadOnlyList<string> PreviewLines
    {
        get => _previewLines;
        private set => this.RaiseAndSetIfChanged(ref _previewLines, value);
    }

    public bool IsValid
    {
        get => _isValid;
        private set => this.RaiseAndSetIfChanged(ref _isValid, value);
    }

    /// <summary>Global scope is offered only when the owner may delegate it and the token is not bound (D3 rule 4).</summary>
    public bool IsGlobalScopeOffered
    {
        get => _isGlobalScopeOffered;
        private set => this.RaiseAndSetIfChanged(ref _isGlobalScopeOffered, value);
    }

    public string ExpiryHint => string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.ExpiryTooFar), MaxLifetimeDays);

    public string? Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    /// <summary>The local date the token expires on; it is sent at the time of day of the request.</summary>
    public DateTime? ExpiryDate
    {
        get => _expiryDate;
        set => Set(ref _expiryDate, value?.Date);
    }

    public bool NoBinding
    {
        get => _noBinding;
        set => Set(ref _noBinding, value);
    }

    public ApiTokenEntityChoice? SelectedEntity
    {
        get => _selectedEntity;
        set => Set(ref _selectedEntity, value);
    }

    public ApiTokenOwnerChoice? SelectedOwner
    {
        get => _selectedOwner;
        set => Set(ref _selectedOwner, value);
    }

    public bool GlobalScope
    {
        get => _globalScope;
        set => Set(ref _globalScope, value && IsGlobalScopeOffered);
    }

    /// <summary>The owner's display name in Own mode, for the preview's reach line.</summary>
    public string? OwnerName
    {
        get => _ownerName;
        set => Set(ref _ownerName, value);
    }

    /// <summary>
    /// Takes the scope catalogue and what the owner may delegate. On a reload (another owner) a chosen scope the new
    /// owner cannot use is unchosen rather than kept; the expiry is defaulted only the first time.
    /// </summary>
    public void Load(IReadOnlyList<ApiTokenScopeDefinition> catalog, ApiTokenDelegable delegable)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _delegable = delegable ?? throw new ArgumentNullException(nameof(delegable));

        MaxLifetimeDays = delegable.MaxLifetimeDays > 0 ? delegable.MaxLifetimeDays : ApiTokenPolicy.Default.MaxLifetimeDays;
        DefaultLifetimeDays = Math.Min(MaxLifetimeDays,
            delegable.DefaultLifetimeDays > 0 ? delegable.DefaultLifetimeDays : ApiTokenPolicy.Default.DefaultLifetimeDays);
        this.RaisePropertyChanged(nameof(ExpiryHint));

        _permissionNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var permission in delegable.Permissions)
            _permissionNames.TryAdd(permission.Key, string.IsNullOrWhiteSpace(permission.Name) ? permission.Key : permission.Name);

        var chosen = new HashSet<string>(_scopes.Where(s => s.IsSelected).Select(s => s.Name), StringComparer.Ordinal);
        var choices = new List<ApiTokenScopeChoice>();
        foreach (var definition in catalog.Where(e => e.OfferedAtIssuance))
        {
            var missing = definition.Required.Where(k => !_permissionNames.ContainsKey(k)).ToList();
            var reason = missing.Count == 0
                ? null
                : string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.ScopeUnavailable), definition.Name,
                    string.Join(", ", missing));
            var choice = new ApiTokenScopeChoice(definition, Describe(definition), reason, Recompute);
            choice.Restore(chosen.Contains(definition.Name));
            choices.Add(choice);
        }

        Scopes = choices;
        if (!_loaded)
        {
            _loaded = true;
            _expiryDate = _today().Date.AddDays(DefaultLifetimeDays);
            this.RaisePropertyChanged(nameof(ExpiryDate));
        }

        Recompute();
    }

    /// <summary>
    /// The request the form describes. <paramref name="now"/> is local; the expiry is the chosen day at its time of day,
    /// never past the ceiling. Throws when the form is not valid: the handler re-checks whatever the button said (IX-4).
    /// </summary>
    public ApiTokenIssueRequest BuildRequest(DateTime now)
    {
        Recompute();
        if (!IsValid) throw new InvalidOperationException($"The token form is not complete: {string.Join(" ", Problems)}");

        var local = DateTime.SpecifyKind(_expiryDate!.Value.Date + now.TimeOfDay, DateTimeKind.Local).ToUniversalTime();
        var ceiling = DateTime.SpecifyKind(now, DateTimeKind.Local).ToUniversalTime().AddDays(MaxLifetimeDays);

        var permissions = RequiredKeys().ToList();
        if (_globalScope && IsGlobalScopeOffered) permissions.Add(GlobalScopePermission.PermissionKey);

        return new ApiTokenIssueRequest
        {
            Name = _name!.Trim(),
            Scopes = SelectedScopes().Select(s => s.Name).ToList(),
            ExpiresAt = local > ceiling ? ceiling : local,
            EntityId = _noBinding ? null : _selectedEntity?.Id,
            Permissions = permissions,
            ActsAsUserId = Mode == ApiTokenListMode.All ? _selectedOwner?.Id : null
        };
    }

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        this.RaiseAndSetIfChanged(ref field, value, name);
        Recompute();
    }

    private IEnumerable<ApiTokenScopeChoice> SelectedScopes() => _scopes.Where(s => s.IsSelected);

    private IEnumerable<string> RequiredKeys() =>
        ApiTokenScopeCatalog.RequiredFor(SelectedScopes().Select(s => s.Name));

    private string Describe(ApiTokenScopeDefinition definition)
    {
        var text = _localize(definition.DescriptionKey);
        return string.IsNullOrWhiteSpace(text) || text == definition.DescriptionKey ? definition.Description : text;
    }

    private void Recompute()
    {
        var offered = _delegable.GlobalScopeOfferable && _noBinding;
        IsGlobalScopeOffered = offered;
        if (!offered && _globalScope)
        {
            _globalScope = false;
            this.RaisePropertyChanged(nameof(GlobalScope));
        }

        var selected = SelectedScopes().ToList();
        Permissions = RequiredKeys().Select(key => new ApiTokenPermissionLine(key,
            _permissionNames.GetValueOrDefault(key, key),
            string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.NeededByScope),
                string.Join(", ", selected.Where(s => s.Definition.Required.Contains(key)).Select(s => s.Name))),
            IsLocked: true)).ToList();

        Problems = FindProblems(selected);
        this.RaisePropertyChanged(nameof(ProblemsText));
        this.RaisePropertyChanged(nameof(HasProblems));
        IsValid = Problems.Count == 0;
        PreviewLines = Preview(selected);
    }

    private List<string> FindProblems(IReadOnlyList<ApiTokenScopeChoice> selected)
    {
        var problems = new List<string>();
        var today = _today().Date;

        if (string.IsNullOrWhiteSpace(_name)) problems.Add(_localize(ApiTokenText.NeedsName));
        else if (_name.Trim().Length > NameMaxLength)
            problems.Add(string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.NameTooLong), NameMaxLength));
        if (Mode == ApiTokenListMode.All && _selectedOwner == null) problems.Add(_localize(ApiTokenText.OwnerRequired));
        if (selected.Count == 0) problems.Add(_localize(ApiTokenText.NeedsScope));
        // A scope that only widens another (entities:move over entities:write) is refused by the
        // server without it; say so here rather than after the round trip (T719).
        foreach (var (scope, needs) in ApiTokenScopeCatalog.MissingCompanions(selected.Select(s => s.Name)))
            problems.Add(string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.ScopeNeedsScope), scope, needs));
        if (_expiryDate is not { } expiry) problems.Add(_localize(ApiTokenText.ExpiryRequired));
        else if (expiry <= today) problems.Add(_localize(ApiTokenText.ExpiryInPast));
        else if (expiry > today.AddDays(MaxLifetimeDays)) problems.Add(ExpiryHint);
        if (!_noBinding && _selectedEntity == null) problems.Add(_localize(ApiTokenText.BindingRequired));

        return problems;
    }

    private List<string> Preview(IReadOnlyList<ApiTokenScopeChoice> selected)
    {
        if (selected.Count == 0) return [];

        var lines = selected.Select(s => s.Description).ToList();
        if (!_noBinding && _selectedEntity != null)
            lines.Add(string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.PreviewBound), _selectedEntity.Name));
        else if (_globalScope && IsGlobalScopeOffered)
            lines.Add(_localize(ApiTokenText.PreviewGlobal));
        else
        {
            var owner = Mode == ApiTokenListMode.All ? _selectedOwner?.Name ?? _ownerName : _ownerName;
            lines.Add(string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.PreviewOwnerScope),
                string.IsNullOrWhiteSpace(owner) ? "—" : owner));
        }

        if (_expiryDate is { } expiry)
            lines.Add(string.Format(CultureInfo.CurrentCulture, _localize(ApiTokenText.PreviewNothingElse),
                expiry.ToString("d", CultureInfo.CurrentCulture)));
        return lines;
    }
}
