using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using PasswordTrainer;

namespace Tests.Integration;

[TestFixture]
[Category("Integration")]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class AddPasswordFlowTests
{
    private string _tempDirectory = null!;
    private PasswordTrainerOptions _options = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDirectory = Directory.CreateTempSubdirectory("password-trainer-add-").FullName;
        var dataPath = Path.Combine(_tempDirectory, "data");
        var secretsPath = Path.Combine(_tempDirectory, "secrets");
        Directory.CreateDirectory(dataPath);
        Directory.CreateDirectory(secretsPath);

        var fixturePath = Path.Combine(AppContext.BaseDirectory, "testData");
        File.Copy(Path.Combine(fixturePath, "data", "secrets.json"), Path.Combine(dataPath, "secrets.json"));
        File.Copy(Path.Combine(fixturePath, "secrets", "app_pin_hash"), Path.Combine(secretsPath, "app_pin_hash"));
        File.Copy(Path.Combine(fixturePath, "secrets", "pepper_secret"), Path.Combine(secretsPath, "pepper_secret"));

        _options = new PasswordTrainerOptions { DataPath = dataPath, SecretsPath = secretsPath };
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithValidInput_ShouldPreserveExistingPasswordAndAddNewPassword()
    {
        // Arrange
        const string pin = "1234";
        const string newId = "new-entry";
        const string newPassword = "newpassword";
        var pinHashBefore = await File.ReadAllBytesAsync(_options.GetPinHashFilePath());
        var pepperBefore = await File.ReadAllBytesAsync(_options.GetPepperFilePath());
        var console = Substitute.For<IConsole>();
        var enter = new ConsoleKeyInfo('\0', ConsoleKey.Enter, shift: false, alt: false, control: false);
        var keys = pin.Select(KeyInfo).Append(enter).Concat(newPassword.Select(KeyInfo)).Append(enter).ToArray();
        console.ReadKey(true).Returns(keys[0], keys[1..]);
        console.ReadLine().Returns(newId);
        var command = new AddPasswordCommand(Options.Create(_options), console, new SystemFile(), new AesGcmSecretsEncryption());

        // Act
        var exitCode = await command.ExecuteAsync(CancellationToken.None);
        var pinHashAfter = await File.ReadAllBytesAsync(_options.GetPinHashFilePath());
        var pepperAfter = await File.ReadAllBytesAsync(_options.GetPepperFilePath());
        await using var factory = new CheckEndpointWebApplicationFactory(dataPath: _options.DataPath);
        using var client = factory.CreateClient();
        using var existingResponse = await client.PostAsJsonAsync(
            "/check", new CheckRequest(pin, "systemtest", Convert.ToBase64String("helloworld"u8.ToArray())));
        using var newResponse = await client.PostAsJsonAsync(
            "/check", new CheckRequest(pin, newId, Convert.ToBase64String(Encoding.UTF8.GetBytes(newPassword))));
        using var wrongPasswordResponse = await client.PostAsJsonAsync(
            "/check", new CheckRequest(pin, newId, Convert.ToBase64String("wrongpassword"u8.ToArray())));

        // Assert
        exitCode.Should().Be(0);
        pinHashAfter.Should().Equal(pinHashBefore);
        pepperAfter.Should().Equal(pepperBefore);
        existingResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        newResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        wrongPasswordResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static ConsoleKeyInfo KeyInfo(char character) =>
        new(character, ConsoleKey.A, shift: false, alt: false, control: false);
}
