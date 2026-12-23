using System.Text;
using System.Text.Json;
using FluentAssertions;
using Isopoh.Cryptography.Argon2;
using Microsoft.Extensions.Options;
using NSubstitute;
using PasswordTrainer;

namespace Tests.Unit;

[TestFixture]
[Category("Unit")]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class InitializeSecretsCommandTests
{
    private const string DataPath = "/data";
    private const string SecretsPath = "/secrets";

    private IConsole _console = null!;
    private IFile _file = null!;
    private ISecretsEncryption _secretsEncryption = null!;
    private InitializeSecretsCommand _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _console = Substitute.For<IConsole>();
        _file = Substitute.For<IFile>();
        _secretsEncryption = Substitute.For<ISecretsEncryption>();

        _secretsEncryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns(string.Empty);

        var options = Substitute.For<IOptions<PasswordTrainerOptions>>();
        options.Value.Returns(new PasswordTrainerOptions { DataPath = DataPath, SecretsPath = SecretsPath });

        _sut = new InitializeSecretsCommand(options, _console, _file, _secretsEncryption);
    }

    [Test]
    public async Task ExecuteAsync_CtrlCDuringPin_ShouldNotWriteAnyFiles()
    {
        // Arrange
        _file.Exists(Arg.Any<string>()).Returns(false);
        _console.ReadKey(true).Returns(CtrlC());

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _console.Received(1).WriteLine();
        await _file.DidNotReceive().WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _file.DidNotReceive().WriteAllBytesAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ExecuteAsync_WithValidInputAndNoPepperFile_ShouldGenerateAndWritePepper()
    {
        // Arrange
        _file.Exists(Path.Combine(SecretsPath, "pepper_secret")).Returns(false);
        SetupConsoleForPin("1234");
        _console.ReadLine().Returns("0"); // zero passwords
        var pepper = Array.Empty<byte>();
        var pinHash = string.Empty;
        _file.When(file => file.WriteAllBytesAsync(Path.Combine(SecretsPath, "pepper_secret"), Arg.Any<byte[]>(), Arg.Any<CancellationToken>()))
            .Do(call => pepper = call.ArgAt<byte[]>(1));
        _file.When(file => file.WriteAllTextAsync(Path.Combine(SecretsPath, "app_pin_hash"), Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(call => pinHash = call.ArgAt<string>(1));

        // Act
        var exitCode = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await _file.Received(1).WriteAllBytesAsync(
            Path.Combine(SecretsPath, "pepper_secret"),
            Arg.Any<byte[]>(),
            Arg.Any<CancellationToken>());
        await _file.Received(1).WriteAllTextAsync(
            Path.Combine(SecretsPath, "app_pin_hash"),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
        await _file.Received(1).WriteAllTextAsync(
            Path.Combine(DataPath, "secrets.json"),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
        Argon2.Verify(pinHash, Encoding.UTF8.GetBytes("1234"), pepper).Should().BeTrue();
        Received.InOrder(() =>
        {
            _ = _file.WriteAllBytesAsync(Path.Combine(SecretsPath, "pepper_secret"), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
            _ = _file.WriteAllTextAsync(Path.Combine(SecretsPath, "app_pin_hash"), Arg.Any<string>(), Arg.Any<CancellationToken>());
            _ = _console.ReadLine();
            _ = _file.WriteAllTextAsync(Path.Combine(DataPath, "secrets.json"), Arg.Any<string>(), Arg.Any<CancellationToken>());
        });
        exitCode.Should().Be(0);
        _console.Received(1).WriteLine("=== PasswordTrainer Init Mode ===");
        _console.Received(1).Write("Enter new App-PIN: ");
        _console.Received(1).Write("How many passwords? ");
        _console.Received(1).WriteLine("=== Init Complete ===");
        // Verify the newline written after masked PIN input (ReadSecretFromConsole on Enter)
        _console.Received(1).WriteLine();
    }

    [Test]
    public async Task ExecuteAsync_WithExistingPepperFile_ShouldReadPepperAndNotWriteIt()
    {
        // Arrange
        _file.Exists(Path.Combine(SecretsPath, "pepper_secret")).Returns(true);
        _file.ReadAllBytesAsync(Path.Combine(SecretsPath, "pepper_secret"), Arg.Any<CancellationToken>())
            .Returns(new byte[32]);
        SetupConsoleForPin("1234");
        _console.ReadLine().Returns("0");

        // Act
        var exitCode = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await _file.DidNotReceive().WriteAllBytesAsync(
            Path.Combine(SecretsPath, "pepper_secret"),
            Arg.Any<byte[]>(),
            Arg.Any<CancellationToken>());
        exitCode.Should().Be(0);
    }

    [Test]
    public async Task ExecuteAsync_WithOnePassword_ShouldWriteEncryptedPasswordDict()
    {
        // Arrange
        _file.Exists(Arg.Any<string>()).Returns(false);
        _console.ReadKey(true).Returns(
            KeyInfo('1'),
            KeyInfo('2'),
            KeyInfo('3'),
            KeyInfo('4'),
            Enter(),     // PIN: 1234
            KeyInfo('p'),
            KeyInfo('a'),
            KeyInfo('s'),
            KeyInfo('s'),
            Enter());    // password: pass
        _console.ReadLine().Returns("1", "my-id"); // count=1, id=my-id
        var pepper = Array.Empty<byte>();
        var json = string.Empty;
        _secretsEncryption.Encrypt(Arg.Any<byte[]>(), Arg.Any<string>()).Returns(call =>
        {
            pepper = call.ArgAt<byte[]>(0);
            json = call.ArgAt<string>(1);
            return "encrypted";
        });

        // Act
        var exitCode = await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        hashes.Should().ContainSingle();
        Argon2.Verify(hashes!["my-id"], Encoding.UTF8.GetBytes("pass"), pepper).Should().BeTrue();
        await _file.Received(1).WriteAllTextAsync(Path.Combine(DataPath, "secrets.json"), "encrypted", Arg.Any<CancellationToken>());
        exitCode.Should().Be(0);
        _console.Received(1).Write("ID #1: ");
        _console.Received(1).Write("Password for 'my-id': ");
    }

    [Test]
    public async Task ExecuteAsync_WhenPinWriteIsCancelled_PropagatesCancellationWithoutWritingSecrets()
    {
        // Arrange
        SetupConsoleForPin("1234");
        _file.WriteAllTextAsync(Path.Combine(SecretsPath, "app_pin_hash"), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new OperationCanceledException()));

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        await _file.Received(1).WriteAllBytesAsync(Path.Combine(SecretsPath, "pepper_secret"), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
        await _file.DidNotReceive().WriteAllTextAsync(Path.Combine(DataPath, "secrets.json"), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ExecuteAsync_WhenPepperWriteFails_PropagatesFailure()
    {
        // Arrange
        SetupConsoleForPin("1234");
        _file.WriteAllBytesAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("Write failed")));

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<IOException>().WithMessage("Write failed");
        await _file.DidNotReceive().WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ExecuteAsync_WithEmptyPin_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _file.Exists(Arg.Any<string>()).Returns(false);
        _console.ReadKey(true).Returns(Enter()); // empty PIN

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("App PIN must not be empty");
    }

    [Test]
    public async Task ExecuteAsync_WithNonNumericPasswordCount_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _file.Exists(Arg.Any<string>()).Returns(false);
        SetupConsoleForPin("1234");
        _console.ReadLine().Returns("abc"); // non-numeric count

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Please enter a valid number.");
    }

    [Test]
    public async Task ExecuteAsync_WithEmptyPassword_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _file.Exists(Arg.Any<string>()).Returns(false);
        _console.ReadKey(true).Returns(
            KeyInfo('1'),
            KeyInfo('2'),
            KeyInfo('3'),
            KeyInfo('4'),
            Enter(),  // PIN: 1234
            Enter()); // empty password
        _console.ReadLine().Returns("1", "my-id");

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Password must not be empty");
    }

    [Test]
    public async Task ExecuteAsync_CtrlCDuringPassword_ShouldNotWriteSecrets()
    {
        // Arrange
        _file.Exists(Arg.Any<string>()).Returns(false);
        _console.ReadKey(true).Returns(
            KeyInfo('1'),
            KeyInfo('2'),
            KeyInfo('3'),
            KeyInfo('4'),
            Enter(), // PIN: 1234
            CtrlC()); // Ctrl+C while entering the password
        _console.ReadLine().Returns("1", "my-id");

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        await _file.Received(1).WriteAllTextAsync(Path.Combine(SecretsPath, "app_pin_hash"), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _file.DidNotReceive().WriteAllTextAsync(
            Path.Combine(DataPath, "secrets.json"),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
        _secretsEncryption.DidNotReceive().Encrypt(Arg.Any<byte[]>(), Arg.Any<string>());
    }

    [TestCase("pin")]
    [TestCase("count")]
    [TestCase("id")]
    [TestCase("password")]
    public async Task ExecuteAsync_WhenCancelledDuringInput_ReturnsWithoutWaitingForConsole(string input)
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        using var releaseInput = new ManualResetEventSlim();
        var inputStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var keyCount = 0;
        var lineCount = 0;
        _console.ReadKey(true).Returns(_ =>
        {
            keyCount++;
            if ((string.Equals(input, "pin", StringComparison.Ordinal) && keyCount == 1) ||
                (string.Equals(input, "password", StringComparison.Ordinal) && keyCount == 3))
            {
                inputStarted.SetResult();
                releaseInput.Wait(CancellationToken.None);
                inputFinished.SetResult();
            }

            return keyCount == 2 ? Enter() : KeyInfo('1');
        });
        _console.ReadLine().Returns(_ =>
        {
            lineCount++;
            if ((string.Equals(input, "count", StringComparison.Ordinal) && lineCount == 1) ||
                (string.Equals(input, "id", StringComparison.Ordinal) && lineCount == 2))
            {
                inputStarted.SetResult();
                releaseInput.Wait(CancellationToken.None);
                inputFinished.SetResult();
            }

            return lineCount == 1 ? "1" : "my-id";
        });

        // Act
        var command = _sut.ExecuteAsync(cancellation.Token);
        try
        {
            await inputStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            await cancellation.CancelAsync();
            var act = async () => await command.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);

            // Assert
            await act.Should().ThrowAsync<OperationCanceledException>();
            await AssertCancellationFilesAsync(input);
        }
        finally
        {
            releaseInput.Set();
            if (inputStarted.Task.IsCompleted)
            {
                await inputFinished.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            }
        }
    }

    [Test]
    public async Task ExecuteAsync_WithNullIdFromConsole_ShouldThrowInvalidOperationException()
    {
        // Arrange — ReadLine returns null for the ID slot, triggering the null-guard
        _file.Exists(Arg.Any<string>()).Returns(false);
        SetupConsoleForPin("1234");
        _console.ReadLine().Returns("1", (string?)null); // count=1, then null for ID

        // Act
        var act = async () => await _sut.ExecuteAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("ID must not be empty");
    }

    private static ConsoleKeyInfo CtrlC() =>
        new('\0', ConsoleKey.C, shift: false, alt: false, control: true);

    private static ConsoleKeyInfo KeyInfo(char c) =>
        new(c, ConsoleKey.A, shift: false, alt: false, control: false);

    private static ConsoleKeyInfo Enter() =>
        new('\0', ConsoleKey.Enter, shift: false, alt: false, control: false);

    private void SetupConsoleForPin(string pin)
    {
        var keys = pin.Select(KeyInfo).Append(Enter()).ToArray();
        _console.ReadKey(true).Returns(keys[0], keys[1..]);
    }

    private async Task AssertCancellationFilesAsync(string input)
    {
        await _file.DidNotReceive().WriteAllTextAsync(Path.Combine(DataPath, "secrets.json"), Arg.Any<string>(), Arg.Any<CancellationToken>());
        if (string.Equals(input, "pin", StringComparison.Ordinal))
        {
            await _file.DidNotReceive().WriteAllBytesAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
            await _file.DidNotReceive().WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        }
        else
        {
            await _file.Received(1).WriteAllBytesAsync(Path.Combine(SecretsPath, "pepper_secret"), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
            await _file.Received(1).WriteAllTextAsync(Path.Combine(SecretsPath, "app_pin_hash"), Arg.Any<string>(), Arg.Any<CancellationToken>());
        }
    }
}
