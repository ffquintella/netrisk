using System.Text;
using static BCrypt.Net.BCrypt;

namespace ServerServices.Security;

/// <summary>
/// The bcrypt comparison a refused password still costs (S60 T435, threat case 3), so a security-key account answers
/// Basic in the time a wrong password takes. Compared against the stored value while it is a bcrypt hash, otherwise
/// (a destroyed password, D6) against a decoy at <see cref="WorkFactor"/>. The outcome is always discarded.
/// </summary>
public static class PasswordComparisonDecoy
{
    /// <summary>The bcrypt work factor of every hash <c>UsersService</c> writes.</summary>
    public const int WorkFactor = 15;

    /// <summary>A hash of 32 random bytes nobody keeps, made once per process; never allowed to grant anything.</summary>
    private static readonly Lazy<string> Decoy =
        new(() => HashPassword(Tools.RandomGenerator.RandomToken(32), WorkFactor), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Makes the decoy off the request path, so the first refused attempt does not also pay for making it.</summary>
    public static void Warm() => _ = Decoy.Value;

    /// <summary>The observer of the calling async flow, if a test started one.</summary>
    private static readonly AsyncLocal<SpendObserver?> CurrentObserver = new();

    /// <summary>
    /// Counts the comparisons <see cref="Spend"/> runs in the calling async flow from now on, so a test can prove that a
    /// refusal paid the decoy's cost without timing it. It observes only; nothing it counts changes. Per async flow, so
    /// tests running in parallel never see each other's comparisons.
    /// </summary>
    public static SpendObserver Observe()
    {
        var observer = new SpendObserver();
        CurrentObserver.Value = observer;
        return observer;
    }

    /// <summary>The count <see cref="Observe"/> hands out; disposing it stops the counting.</summary>
    public sealed class SpendObserver : IDisposable
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        internal void Record() => Interlocked.Increment(ref _count);

        public void Dispose()
        {
            if (ReferenceEquals(CurrentObserver.Value, this)) CurrentObserver.Value = null;
        }
    }

    /// <summary>Spends one bcrypt comparison of <paramref name="password"/>; the outcome is not returned.</summary>
    public static void Spend(byte[]? stored, string password)
    {
        CurrentObserver.Value?.Record();

        var hash = stored is { Length: > 0 } ? Encoding.UTF8.GetString(stored) : null;

        if (IsBcryptHash(hash))
        {
            try
            {
                _ = Verify(password, hash);
                return;
            }
            catch (Exception)
            {
                // Shaped like a hash but refused by the library: fall through to the decoy, never return early.
            }
        }

        _ = Verify(password, Decoy.Value);
    }

    /// <summary>Whether the value has the shape of a bcrypt hash: <c>$2?$NN$</c> and 60 characters.</summary>
    internal static bool IsBcryptHash(string? value) =>
        value is { Length: 60 } && value.StartsWith("$2", StringComparison.Ordinal) && value[3] == '$' && value[6] == '$';
}
