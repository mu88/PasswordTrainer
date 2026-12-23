using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Isopoh.Cryptography.Argon2;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using PasswordTrainer;

namespace Tests.Unit;

[TestFixture]
[Category("Unit")]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class AddPasswordCommandTests
{
    private const string Pin = "1234";
    private const string Password = "new-password";
    private const string OldHash = "legacy-hash";
    private static readonly byte[] OriginalPepper = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
    private static readonly Lazy<string> PinHash = new(() => Argon2.Hash(Encoding.UTF8.GetBytes(Pin), OriginalPepper));
    private readonly PasswordTrainerOptions _options = new() { DataPath = "/data", SecretsPath = "/secrets" };
    private readonly IConsole _console = Substitute.For<IConsole>();
    private readonly IFile _file = Substitute.For<IFile>();
    private readonly ISecretsEncryption _encryption = Substitute.For<ISecretsEncryption>();
    private byte[] _pepper = null!;
    private AddPasswordCommand _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _pepper = OriginalPepper.ToArray();
        _file.ReadAllBytesAsync(_options.GetPepperFilePath(), Arg.Any<CancellationToken>()).Returns(_pepper);
        _file.ReadAllTextAsync(_options.GetPinHashFilePath(), Arg.Any<CancellationToken>()).Returns(PinHash.Value);
        _file.ReadAllTextAsync(_options.GetSecretsFilePath(), Arg.Any<CancellationToken>()).Returns("encrypted-store");
        _encryption.Decrypt(Arg.Any<byte[]>(), "encrypted-store").Returns(JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["legacy"] = OldHash,
        }));
        _encryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns("new-encrypted-store");
        SetInput(Pin, "new-id", Password);
        _sut = new AddPasswordCommand(Options.Create(_options), _console, _file, _encryption);
    }

    [Test]
    public async Task ExecuteAsync_ValidInput_PreservesExistingHashAndWritesNewHash()
    {
        // Arrange
        string? encryptedJson = null;
        _encryption.When(encryption => encryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()))
            .Do(call => encryptedJson = call.ArgAt<string>(1));

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().Be(0);
        var store = JsonSerializer.Deserialize<Dictionary<string, string>>(encryptedJson!)!;
        store["legacy"].Should().Be(OldHash);
        Argon2.Verify(store["new-id"], Encoding.UTF8.GetBytes(Password), OriginalPepper).Should().BeTrue();
        await _file.Received(1).WriteAllTextAsync(_options.GetSecretsFilePath(), "new-encrypted-store", Arg.Any<CancellationToken>());
        await _file.DidNotReceive().WriteAllBytesAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
        _pepper.Should().OnlyContain(value => value == 0);
        _console.Received(Pin.Length + Password.Length).Write("*");
        _console.Received(Pin.Length + Password.Length + 2).ReadKey(true);
        _console.Received(1).Write("Enter App-PIN: ");
        _console.Received(1).Write("ID: ");
        _console.Received(1).Write("Password: ");
        var consoleText = string.Concat(_console.ReceivedCalls()
            .SelectMany(call => call.GetArguments())
            .OfType<string>());
        consoleText.Should().NotContain(Pin).And.NotContain(Password);
    }

    [Test]
    public async Task ExecuteAsync_SuccessOutputFailsAfterWrite_PropagatesFailure()
    {
        // Arrange
        _console.When(console => console.WriteLine("Password added."))
            .Do(_ => throw new IOException("output unavailable"));

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<IOException>().WithMessage("output unavailable");
        await _file.Received(1).WriteAllTextAsync(_options.GetSecretsFilePath(), "new-encrypted-store", Arg.Any<CancellationToken>());
        _console.DidNotReceive().WriteLine("Unable to add password.");
        _pepper.Should().OnlyContain(value => value == 0);
    }

    [Test]
    public async Task ExecuteAsync_WritePending_DoesNotReportSuccessBeforeWriteCompletes()
    {
        // Arrange
        var writeCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _file.WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                writeStarted.TrySetResult();
                return writeCompleted.Task;
            });

        // Act
        var run = _sut.ExecuteAsync(CancellationToken.None);
        await writeStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var successReportedBeforeWriteCompleted = _console.ReceivedCalls().Any(call =>
            string.Equals(call.GetMethodInfo().Name, nameof(IConsole.WriteLine), StringComparison.Ordinal) &&
            call.GetArguments().Contains("Password added."));
        writeCompleted.SetResult();
        var result = await run;

        // Assert
        result.Should().Be(0);
        successReportedBeforeWriteCompleted.Should().BeFalse();
        _console.Received(1).WriteLine("Password added.");
    }

    [TestCase("wrong")]
    [TestCase("")]
    public async Task ExecuteAsync_InvalidPin_DoesNotReadOrWriteStore(string pin)
    {
        // Arrange
        SetInput(pin, "new-id", Password);

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().NotBe(0);
        await _file.DidNotReceive().ReadAllTextAsync(_options.GetSecretsFilePath(), Arg.Any<CancellationToken>());
        await AssertNoWriteAsync();
        _console.Received(1).WriteLine("Unable to add password.");
        _pepper.Should().OnlyContain(value => value == 0);
    }

    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("{")]
    [TestCase("{\"a\":null}")]
    [TestCase("{\"a\":42}")]
    [TestCase("{\"a\":\"x\",\"a\":\"y\"}")]
    [TestCase("{\"id\":\"x\",\"\\u0069d\":\"y\"}")]
    public async Task ExecuteAsync_InvalidStore_DoesNotWrite(string json)
    {
        // Arrange
        _encryption.Decrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns(json);

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<JsonException>();
        await AssertNoWriteAsync();
        _encryption.DidNotReceive().Encrypt(Arg.Any<byte[]>(), Arg.Any<string>());
        _pepper.Should().OnlyContain(value => value == 0);
    }

    [Test]
    public void HashWithClear_ValidBytes_ClearsInputAndProducesVerifiableHash()
    {
        // Arrange
        var bytes = Encoding.UTF8.GetBytes(Password);

        // Act
        var hash = SecretHashing.HashWithClear(bytes, OriginalPepper);

        // Assert
        bytes.Should().OnlyContain(value => value == 0);
        Argon2.Verify(hash, Encoding.UTF8.GetBytes(Password), OriginalPepper).Should().BeTrue();
    }

    [Test]
    public async Task ExecuteAsync_EmptyStore_AddsFirstEntry()
    {
        // Arrange
        _encryption.Decrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns("{}");

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().Be(0);
        await _file.Received(1).WriteAllTextAsync(_options.GetSecretsFilePath(), "new-encrypted-store", Arg.Any<CancellationToken>());
    }

    [TestCase(null, "ID must not be empty or exceed 128 characters.")]
    [TestCase("", "ID must not be empty or exceed 128 characters.")]
    [TestCase("  ", "ID must not be empty or exceed 128 characters.")]
    [TestCase("legacy", "ID already exists.")]
    public async Task ExecuteAsync_InvalidOrExistingId_DoesNotWrite(string? id, string expectedMessage)
    {
        // Arrange
        SetInput(Pin, id, Password);

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().NotBe(0);
        await AssertNoWriteAsync();
        _console.Received(1).WriteLine(expectedMessage);
        if (!string.IsNullOrWhiteSpace(id))
        {
            _console.ReceivedCalls().SelectMany(call => call.GetArguments()).OfType<string>()
                .Should().NotContain(id);
        }
    }

    [TestCase(128, true)]
    [TestCase(129, false)]
    public async Task ExecuteAsync_IdLength_EnforcesApiLimit(int length, bool accepted)
    {
        // Arrange
        SetInput(Pin, new string('i', length), Password);

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        (result == 0).Should().Be(accepted);
        if (!accepted)
        {
            await AssertNoWriteAsync();
            _console.Received(1).WriteLine("ID must not be empty or exceed 128 characters.");
        }
    }

    [TestCase(96, true)]
    [TestCase(97, false)]
    public async Task ExecuteAsync_Utf8PasswordByteLength_EnforcesLimit(int byteLength, bool accepted)
    {
        // Arrange
        var password = new string('ä', byteLength / 2) + (byteLength % 2 == 0 ? string.Empty : "x");
        SetInput(Pin, "new-id", password);

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        (result == 0).Should().Be(accepted);
        if (!accepted)
        {
            await AssertNoWriteAsync();
            _console.Received(1).WriteLine("Password must not exceed 96 UTF-8 bytes.");
        }
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task ExecuteAsync_BlankPassword_DoesNotWrite(string password)
    {
        // Arrange
        SetInput(Pin, "new-id", password);

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().NotBe(0);
        await AssertNoWriteAsync();
        _console.Received(1).WriteLine("Password must not be empty.");
    }

    [TestCase("Legacy")]
    [TestCase(" Legacy ")]
    public async Task ExecuteAsync_CaseSensitiveAndUntrimmedIds_PreservesOldIds(string newId)
    {
        // Arrange
        _encryption.Decrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns(
            JsonSerializer.Serialize(new Dictionary<string, string> { ["legacy"] = OldHash, ["LEGACY"] = " ", [string.Empty] = string.Empty }));
        SetInput(Pin, newId, Password);
        string? encryptedJson = null;
        _encryption.When(encryption => encryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()))
            .Do(call => encryptedJson = call.ArgAt<string>(1));

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().Be(0);
        var store = JsonSerializer.Deserialize<Dictionary<string, string>>(encryptedJson!)!;
        store.Keys.Should().BeEquivalentTo("legacy", "LEGACY", string.Empty, newId);
        store["legacy"].Should().Be(OldHash);
        store["LEGACY"].Should().Be(" ");
        store[string.Empty].Should().BeEmpty();
    }

    [Test]
    public async Task ExecuteAsync_LegacyPinLongerThanApiLimit_IsAccepted()
    {
        // Arrange
        var longPin = new string('p', 129);
        _file.ReadAllTextAsync(_options.GetPinHashFilePath(), Arg.Any<CancellationToken>())
            .Returns(Argon2.Hash(Encoding.UTF8.GetBytes(longPin), OriginalPepper));
        SetInput(longPin, "new-id", Password);

        // Act
        var result = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        result.Should().Be(0);
        await _file.Received(1).WriteAllTextAsync(_options.GetSecretsFilePath(), "new-encrypted-store", Arg.Any<CancellationToken>());
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExecuteAsync_ControlC_DoesNotWrite(bool duringPassword)
    {
        // Arrange
        var keys = duringPassword ? Keys(Pin).Append(CtrlC()).ToArray() : [CtrlC()];
        _console.ReadKey(true).Returns(keys[0], keys[1..]);

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        await AssertNoWriteAsync();
        if (!duringPassword)
        {
            await _file.DidNotReceive().ReadAllBytesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
            _console.DidNotReceive().WriteLine("Unable to add password.");
        }
    }

    [Test]
    public async Task ExecuteAsync_CancelledBeforeInput_DoesNotReadOrWrite()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        // Act
        var act = async () => await _sut.ExecuteAsync(cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _console.DidNotReceive().Write("Enter App-PIN: ");
        _console.DidNotReceive().ReadKey(Arg.Any<bool>());
        await AssertNoWriteAsync();
    }

    [Test]
    public async Task ExecuteAsync_NoTty_PropagatesFailureWithoutWriting()
    {
        // Arrange
        _console.ReadKey(true).Throws(new InvalidOperationException("sensitive exception"));

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("sensitive exception");
        await AssertNoWriteAsync();
        _console.DidNotReceive().WriteLine(Arg.Is<string>(message => message.Contains("sensitive exception")));
    }

    [Test]
    public async Task ExecuteAsync_CancelledBeforeWrite_DoesNotWrite()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        _encryption.When(encryption => encryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()))
            .Do(_ => cancellation.Cancel());

        // Act
        var act = async () => await _sut.ExecuteAsync(cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        await AssertNoWriteAsync();
        _pepper.Should().OnlyContain(value => value == 0);
    }

    [Test]
    public async Task ExecuteAsync_CancelledWhileDecrypting_DoesNotPromptForId()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        _encryption.Decrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns(_ =>
        {
            cancellation.Cancel();
            return "{}";
        });

        // Act
        var act = async () => await _sut.ExecuteAsync(cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _console.DidNotReceive().Write("ID: ");
        _console.DidNotReceive().ReadLine();
        await AssertNoWriteAsync();
        _pepper.Should().OnlyContain(value => value == 0);
    }

    [TestCase("pin")]
    [TestCase("id")]
    [TestCase("password")]
    public async Task ExecuteAsync_CancellationDuringBlockedInput_PropagatesWithoutWaitingForInput(string prompt)
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        using var releaseInput = new ManualResetEventSlim();
        var inputStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pinKeys = Keys(Pin).ToArray();
        var keyIndex = 0;
        if (string.Equals(prompt, "id", StringComparison.Ordinal))
        {
            _console.ReadLine().Returns(_ =>
            {
                inputStarted.TrySetResult();
                releaseInput.Wait(CancellationToken.None);
                inputReleased.TrySetResult();
                return "new-id";
            });
        }
        else
        {
            _console.ReadKey(true).Returns(_ =>
            {
                if (string.Equals(prompt, "password", StringComparison.Ordinal) && keyIndex < pinKeys.Length)
                {
                    return pinKeys[keyIndex++];
                }

                inputStarted.TrySetResult();
                releaseInput.Wait(CancellationToken.None);
                inputReleased.TrySetResult();
                return new ConsoleKeyInfo('\0', ConsoleKey.Enter, false, false, false);
            });
        }

        // Act
        var cancellationToken = cancellation.Token;
        var run = _sut.ExecuteAsync(cancellationToken);
        try
        {
            await inputStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            await cancellation.CancelAsync();
            var act = async () => await run.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            // Assert
            await act.Should().ThrowAsync<OperationCanceledException>();
            await AssertNoWriteAsync();
            _console.DidNotReceive().WriteLine("Password added.");
            _console.DidNotReceive().WriteLine("Unable to add password.");
            if (!string.Equals(prompt, "pin", StringComparison.Ordinal))
            {
                _pepper.Should().OnlyContain(value => value == 0);
            }
        }
        finally
        {
            releaseInput.Set();
            await inputReleased.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    [TestCase("read")]
    [TestCase("decrypt")]
    [TestCase("encrypt")]
    [TestCase("write")]
    public async Task ExecuteAsync_Failure_PropagatesWithoutLeakingDetails(string failure)
    {
        // Arrange
        switch (failure)
        {
            case "read":
                _file.ReadAllTextAsync(_options.GetSecretsFilePath(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(new IOException("sensitive exception"));
                break;
            case "decrypt":
                _encryption.Decrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Throws(new CryptographicException("sensitive exception"));
                break;
            case "encrypt":
                _encryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Throws(new CryptographicException("sensitive exception"));
                break;
            case "write":
                _file.WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                    .ThrowsAsync(new IOException("sensitive exception"));
                break;
        }

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<Exception>().WithMessage("sensitive exception");
        _console.DidNotReceive().WriteLine(Arg.Is<string>(message => message.Contains("sensitive exception")));
        _console.DidNotReceive().WriteLine("Password added.");
        _pepper.Should().OnlyContain(value => value == 0);
        if (string.Equals(failure, "write", StringComparison.Ordinal))
        {
            await _file.Received(1).WriteAllTextAsync(_options.GetSecretsFilePath(), "new-encrypted-store", Arg.Any<CancellationToken>());
        }
    }

    private static ConsoleKeyInfo CtrlC() => new('\0', ConsoleKey.C, false, false, true);

    private static IEnumerable<ConsoleKeyInfo> Keys(string text) =>
        text.Select(character => new ConsoleKeyInfo(character, ConsoleKey.A, false, false, false))
            .Append(new ConsoleKeyInfo('\0', ConsoleKey.Enter, false, false, false));

    private void SetInput(string pin, string? id, string password)
    {
        var keys = Keys(pin).Concat(Keys(password)).ToArray();
        _console.ReadKey(true).Returns(keys[0], keys[1..]);
        _console.ReadLine().Returns(id);
    }

    private async Task AssertNoWriteAsync()
    {
        await _file.DidNotReceive().WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _file.DidNotReceive().WriteAllBytesAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

}
