using FluentAssertions;
using NSubstitute;
using PasswordTrainer;

namespace Tests.Unit;

[TestFixture]
[Category("Unit")]
public class SecretConsoleTests
{
    [TestCase('c', ConsoleKey.C, false, "c1")]
    [TestCase('\u0001', ConsoleKey.A, true, "1")]
    public async Task ReadAsync_WithNonCancellingKey_ReturnsMaskedText(char keyChar, ConsoleKey key, bool control, string expected)
    {
        // Arrange
        var console = Substitute.For<IConsole>();
        console.ReadKey(true).Returns(
            new ConsoleKeyInfo(keyChar, key, shift: false, alt: false, control: control),
            Key('1', ConsoleKey.D1),
            Key('\0', ConsoleKey.Enter));

        // Act
        var result = await SecretConsole.ReadAsync(console, CancellationToken.None);

        // Assert
        result.Should().Be(expected);
        console.Received(expected.Length).Write("*");
        console.Received(1).WriteLine();
        console.Received(3).ReadKey(true);
    }

    [TestCase(ConsoleKey.Backspace)]
    [TestCase(ConsoleKey.Delete)]
    public async Task ReadAsync_WithEditingKey_RemovesLastCharacterAndIgnoresEmptyInput(ConsoleKey editingKey)
    {
        // Arrange
        var console = Substitute.For<IConsole>();
        console.ReadKey(true).Returns(
            Key('\0', editingKey),
            Key('1', ConsoleKey.D1),
            Key('2', ConsoleKey.D2),
            Key('\0', editingKey),
            Key('3', ConsoleKey.D3),
            Key('\0', ConsoleKey.Enter));

        // Act
        var result = await SecretConsole.ReadAsync(console, CancellationToken.None);

        // Assert
        result.Should().Be("13");
        console.Received(3).Write("*");
        console.Received(1).Write("\b \b");
        console.Received(1).WriteLine();
    }

    [Test]
    public async Task ReadAsync_WithCtrlC_ThrowsOperationCanceledException()
    {
        // Arrange
        var console = Substitute.For<IConsole>();
        console.ReadKey(true).Returns(new ConsoleKeyInfo('\0', ConsoleKey.C, shift: false, alt: false, control: true));

        // Act
        var act = async () => await SecretConsole.ReadAsync(console, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        console.Received(1).WriteLine();
        console.DidNotReceive().Write(Arg.Any<string>());
    }

    [Test]
    public async Task ReadAsync_WithAlreadyCancelledToken_ThrowsWithoutReading()
    {
        // Arrange
        var console = Substitute.For<IConsole>();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        // Act
        var act = async () => await SecretConsole.ReadAsync(console, cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        console.DidNotReceive().ReadKey(Arg.Any<bool>());
    }

    [Test]
    public void Read_WhenCancelledDuringKeyRead_DoesNotProcessKey()
    {
        // Arrange
        var console = Substitute.For<IConsole>();
        using var cancellation = new CancellationTokenSource();
        var firstKey = true;
        console.ReadKey(true).Returns(_ =>
        {
            if (!firstKey)
            {
                return Key('\0', ConsoleKey.Enter);
            }

            firstKey = false;
            cancellation.Cancel();
            return Key('x', ConsoleKey.X);
        });

        // Act
        var act = () => SecretConsole.Read(console, cancellation.Token);

        // Assert
        act.Should().Throw<OperationCanceledException>();
        console.Received(1).ReadKey(true);
        console.DidNotReceive().Write(Arg.Any<string>());
        console.DidNotReceive().WriteLine();
    }

    private static ConsoleKeyInfo Key(char character, ConsoleKey key) =>
        new(character, key, shift: false, alt: false, control: false);
}
