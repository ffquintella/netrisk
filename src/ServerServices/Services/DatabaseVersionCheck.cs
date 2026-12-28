namespace ServerServices.Services;

public enum DatabaseVersionState
{
    /// <summary>The database is at the version this build targets.</summary>
    UpToDate,

    /// <summary>The database is older than this build: numbered scripts can be applied.</summary>
    NeedsUpdate,

    /// <summary>
    /// The database is newer than this build knows. Nothing can be applied, and the fix is to deploy a
    /// newer build, not to touch the database.
    /// </summary>
    AheadOfBuild
}

public sealed record DatabaseVersionCheck(DatabaseVersionState State, string Message)
{
    public static DatabaseVersionCheck Evaluate(int currentVersion, int targetVersion)
    {
        if (currentVersion > targetVersion)
            return new DatabaseVersionCheck(DatabaseVersionState.AheadOfBuild,
                $"Database is at version {currentVersion} but this build only targets version {targetVersion}. " +
                "The installed netrisk-console is older than the database; deploy a build that targets " +
                $"{currentVersion} or later. Nothing was changed.");

        return new DatabaseVersionCheck(
            currentVersion == targetVersion ? DatabaseVersionState.UpToDate : DatabaseVersionState.NeedsUpdate,
            "");
    }
}
