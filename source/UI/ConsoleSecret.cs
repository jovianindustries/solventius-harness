using System.Text;

namespace SolventiusHarness.UI;

public static class ConsoleSecret
{
    public static string? Read(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        var typed = new StringBuilder();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!Console.KeyAvailable)
            {
                if (ct.WaitHandle.WaitOne(15))
                {
                    Console.WriteLine();
                    ct.ThrowIfCancellationRequested();
                }
                continue;
            }
            var key = Console.ReadKey(intercept: true);
            if (key.Modifiers.HasFlag(ConsoleModifiers.Control) && key.Key == ConsoleKey.C)
            {
                Console.WriteLine();
                throw new OperationCanceledException(ct);
            }
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return typed.ToString();
            }
            if (key.Key == ConsoleKey.Escape)
            {
                Console.WriteLine();
                return "";
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0)
                {
                    typed.Length--;
                    Console.Write("\b \b");
                }
                continue;
            }
            if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
                Console.Write('•');
            }
        }
    }
}
