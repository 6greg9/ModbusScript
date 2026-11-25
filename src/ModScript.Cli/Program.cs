using System.Text;
using ModScript.Cli;
using ModScript.Runtime;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

ExecutionControl? control = null;
int presses = 0;
Console.CancelKeyPress += (_, e) =>
{
    if (Interlocked.Increment(ref presses) == 1 && control is not null)
    {
        e.Cancel = true;   // 第一次：Stop（執行 finally）
        Console.Error.WriteLine("^C 停止中，執行 finally…（再按一次 Ctrl+C 強制結束）");
        control.Stop();
        return;
    }
    e.Cancel = true;
    Console.Error.WriteLine("^C 強制結束");
    Environment.Exit(CliApp.ExitStopped);
};

var app = new CliApp(Console.Out, Console.Error) { OnRunStarted = c => control = c };
return await app.RunAsync(args);
