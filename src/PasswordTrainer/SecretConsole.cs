using System.Text;

namespace PasswordTrainer;

internal static class SecretConsole
{
    internal static Task<string> ReadAsync(IConsole console, CancellationToken cancellationToken) =>
        Task.Run(() => Read(console, cancellationToken), cancellationToken).WaitAsync(cancellationToken);

    internal static string Read(IConsole console, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        while (true)
        {
            var key = console.ReadKey(true);
            cancellationToken.ThrowIfCancellationRequested();

            if (key.Key == ConsoleKey.C && key.Modifiers.HasFlag(ConsoleModifiers.Control))
            {
                console.WriteLine();
                throw new OperationCanceledException();
            }

            if (key.Key == ConsoleKey.Enter)
            {
                console.WriteLine();
                break;
            }

            if (key.Key is ConsoleKey.Backspace or ConsoleKey.Delete)
            {
                if (sb.Length <= 0)
                {
                    continue;
                }

                sb.Length--;
                console.Write("\b \b");
            }
            else if (!char.IsControl(key.KeyChar))
            {
                sb.Append(key.KeyChar);
                console.Write("*");
            }
        }

        return sb.ToString();
    }
}
