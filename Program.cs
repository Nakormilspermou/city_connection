using System.Net;

namespace CityConnection;

public static class Program
{
    public static async Task Main()
    {
        using var server = new GameServer(IPAddress.Any, 5000);
        using var shutdown = new CancellationTokenSource();

        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };

        try
        {
            await server.RunAsync(shutdown.Token);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            Console.WriteLine("Server is shutting down.");
        }
    }
}
