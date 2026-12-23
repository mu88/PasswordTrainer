using CliWrap;
using CliWrap.Buffered;
using FluentAssertions;

namespace Tests.Integration;

[TestFixture]
[Category("Integration")]
public class AddPasswordCliTests
{
    [Test]
    public async Task AddPassword_WithConfiguredPaths_StartsWithoutInitializingStore()
    {
        // Arrange
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "testData");
        var tempDirectory = Directory.CreateTempSubdirectory("password-trainer-cli-").FullName;
        var dataPath = Path.Combine(tempDirectory, "data");
        var secretsPath = Path.Combine(tempDirectory, "secrets");
        Directory.CreateDirectory(dataPath);
        Directory.CreateDirectory(secretsPath);
        File.Copy(Path.Combine(fixturePath, "data", "secrets.json"), Path.Combine(dataPath, "secrets.json"));
        File.Copy(Path.Combine(fixturePath, "secrets", "app_pin_hash"), Path.Combine(secretsPath, "app_pin_hash"));
        File.Copy(Path.Combine(fixturePath, "secrets", "pepper_secret"), Path.Combine(secretsPath, "pepper_secret"));
        var storePath = Path.Combine(dataPath, "secrets.json");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var originalStore = await File.ReadAllBytesAsync(storePath, timeout.Token);

        // Act
        try
        {
            var result = await Cli.Wrap("dotnet")
                .WithArguments([Path.Combine(AppContext.BaseDirectory, "PasswordTrainer.dll"), "add-password", "--Trainer:DataPath", dataPath, "--Trainer:SecretsPath", secretsPath])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(cancellationToken: timeout.Token);

            // Assert
            result.ExitCode.Should().NotBe(0, "the process has no interactive terminal");
            result.StandardOutput.Should().Contain("Enter App-PIN:").And.NotContain("Init Mode");
            (await File.ReadAllBytesAsync(storePath, timeout.Token)).Should().Equal(originalStore);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }
}
