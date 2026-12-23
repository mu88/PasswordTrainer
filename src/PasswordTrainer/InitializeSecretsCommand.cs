using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Isopoh.Cryptography.Argon2;
using Microsoft.Extensions.Options;

namespace PasswordTrainer;

internal sealed class InitializeSecretsCommand
{
    private readonly PasswordTrainerOptions _passwordTrainerOptions;
    private readonly IConsole _console;
    private readonly IFile _file;
    private readonly ISecretsEncryption _secretsEncryption;

    public InitializeSecretsCommand(
        IOptions<PasswordTrainerOptions> options,
        IConsole console,
        IFile file,
        ISecretsEncryption secretsEncryption)
    {
        _passwordTrainerOptions = options.Value;
        _console = console;
        _file = file;
        _secretsEncryption = secretsEncryption;
    }

    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        _console.WriteLine("=== PasswordTrainer Init Mode ===");

        _console.Write("Enter new App-PIN: ");
        var pin = await SecretConsole.ReadAsync(_console, cancellationToken);

        if (string.IsNullOrWhiteSpace(pin))
        {
            throw new InvalidOperationException("App PIN must not be empty");
        }

        var pepper = await LoadOrCreatePepperAsync(cancellationToken);
        var pinHash = HashWithClear(Encoding.UTF8.GetBytes(pin), pepper);
        await _file.WriteAllTextAsync(_passwordTrainerOptions.GetPinHashFilePath(), pinHash, cancellationToken);

        var passwordDict = await ReadPasswordsAsync(pepper, cancellationToken);

        var encrypted = _secretsEncryption.Encrypt(pepper, JsonSerializer.Serialize(passwordDict));
        await _file.WriteAllTextAsync(_passwordTrainerOptions.GetSecretsFilePath(), encrypted, cancellationToken);

        _console.WriteLine("=== Init Complete ===");

        return 0;
    }

    private static string HashWithClear(byte[] bytes, byte[] pepper)
    {
        // Stryker disable once Block : the try/finally wrapper is security hygiene; removing it would skip Array.Clear which is not observable via the return value
        try
        {
            return Argon2.Hash(bytes, pepper);
        }
        finally
        {
            // Stryker disable once Statement : clearing the passed byte array is security hygiene; not observable from outside the method
            Array.Clear(bytes, 0, bytes.Length);
        }
    }

    private async Task<byte[]> LoadOrCreatePepperAsync(CancellationToken cancellationToken)
    {
        var pepperFile = _passwordTrainerOptions.GetPepperFilePath();
        if (_file.Exists(pepperFile))
        {
            return await _file.ReadAllBytesAsync(pepperFile, cancellationToken);
        }

        var pepper = RandomNumberGenerator.GetBytes(32);
        await _file.WriteAllBytesAsync(pepperFile, pepper, cancellationToken);
        return pepper;
    }

    [SuppressMessage("Design", "MA0076:Do not use implicit culture-sensitive ToString in interpolated strings", Justification = "Sequential display index – culture-invariant formatting not required")]
    private async Task<Dictionary<string, string>> ReadPasswordsAsync(byte[] pepper, CancellationToken cancellationToken)
    {
        var passwordDict = new Dictionary<string, string>(StringComparer.Ordinal);
        _console.Write("How many passwords? ");
        if (!int.TryParse(await ReadLineAsync(cancellationToken), CultureInfo.InvariantCulture, out var count))
        {
            throw new InvalidOperationException("Please enter a valid number.");
        }

        for (var i = 0; i < count; ++i)
        {
            _console.Write($"ID #{i + 1}: ");
            var id = await ReadLineAsync(cancellationToken) ?? throw new InvalidOperationException("ID must not be empty");
            _console.Write($"Password for '{id}': ");
            var password = await SecretConsole.ReadAsync(_console, cancellationToken);

            if (string.IsNullOrWhiteSpace(password))
            {
                throw new InvalidOperationException("Password must not be empty");
            }

            passwordDict[id] = HashWithClear(Encoding.UTF8.GetBytes(password), pepper);
        }

        return passwordDict;
    }

    private Task<string?> ReadLineAsync(CancellationToken cancellationToken) =>
        Task.Run(_console.ReadLine, cancellationToken).WaitAsync(cancellationToken);
}
