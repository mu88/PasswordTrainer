using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace PasswordTrainer;

internal sealed class AddPasswordCommand
{
    private static readonly JsonSerializerOptions StoreJsonOptions = new() { AllowDuplicateProperties = false };
    private readonly PasswordTrainerOptions _options;
    private readonly IConsole _console;
    private readonly IFile _file;
    private readonly ISecretsEncryption _encryption;

    public AddPasswordCommand(IOptions<PasswordTrainerOptions> options, IConsole console, IFile file, ISecretsEncryption encryption)
    {
        _options = options.Value;
        _console = console;
        _file = file;
        _encryption = encryption;
    }

    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _console.Write("Enter App-PIN: ");
        var pin = await SecretConsole.ReadAsync(_console, cancellationToken);

        var pepper = await _file.ReadAllBytesAsync(_options.GetPepperFilePath(), cancellationToken);
        try
        {
            var pinHash = await _file.ReadAllTextAsync(_options.GetPinHashFilePath(), cancellationToken);
            if (!SecretHashing.VerifyPin(pin, pinHash, pepper))
            {
                _console.WriteLine("Unable to add password.");
                return 1;
            }

            var encryptedStore = await _file.ReadAllTextAsync(_options.GetSecretsFilePath(), cancellationToken);
            var store = ReadStore(_encryption.Decrypt(pepper, encryptedStore));
            if (!await TryAddEntryAsync(store, pepper, cancellationToken))
            {
                return 1;
            }

            var encrypted = _encryption.Encrypt(pepper, JsonSerializer.Serialize(store));
            cancellationToken.ThrowIfCancellationRequested();
            await _file.WriteAllTextAsync(_options.GetSecretsFilePath(), encrypted, cancellationToken);
            _console.WriteLine("Password added.");
            return 0;
        }
        finally
        {
            Array.Clear(pepper);
        }
    }

    private static Dictionary<string, string> ReadStore(string json)
    {
        var store = JsonSerializer.Deserialize<Dictionary<string, string>>(json, StoreJsonOptions) ?? throw new JsonException();
        if (store.Values.Any(value => value is null))
        {
            throw new JsonException();
        }

        return store;
    }

    private async Task<bool> TryAddEntryAsync(Dictionary<string, string> store, byte[] pepper, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _console.Write("ID: ");
        var id = await Task.Run(_console.ReadLine, cancellationToken).WaitAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
        {
            _console.WriteLine("ID must not be empty or exceed 128 characters.");
            return false;
        }

        if (store.ContainsKey(id))
        {
            _console.WriteLine("ID already exists.");
            return false;
        }

        _console.Write("Password: ");
        var password = await SecretConsole.ReadAsync(_console, cancellationToken);

        if (string.IsNullOrWhiteSpace(password))
        {
            _console.WriteLine("Password must not be empty.");
            return false;
        }

        if (Encoding.UTF8.GetByteCount(password) > 96)
        {
            _console.WriteLine("Password must not exceed 96 UTF-8 bytes.");
            return false;
        }

        store.Add(id, SecretHashing.HashWithClear(Encoding.UTF8.GetBytes(password), pepper));
        return true;
    }
}
