using System.Text;
using AIEngineTools.Cli;

Console.OutputEncoding = new UTF8Encoding(false);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
return await Commands.RunAsync(args, Console.Out, Console.Error, Console.In, cts.Token);
