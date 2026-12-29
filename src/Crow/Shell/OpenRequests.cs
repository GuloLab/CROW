using System.Diagnostics;
using System.IO;
using System.IO.Pipes;

namespace Crow.Shell;

/// <summary>Projet ouvert depuis l'Explorateur alors que CROW tourne : la seconde instance donne son chemin à la première, puis s'arrête. Réservé au même utilisateur et à la même session.</summary>
static class OpenRequests
{
    const int MaxPath = 32767;
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(3), Turn = TimeSpan.FromSeconds(10); // chacun attend son tour : sur un ordinateur chargé, trois secondes en perdaient
    static readonly string Name = $"CROW.Open.{Process.GetCurrentProcess().SessionId}";

    public static void Send(string path, string? name = null)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name ?? Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(Turn); // attend son tour si plusieurs fichiers sont ouverts ensemble
            using var writer = new StreamWriter(pipe);
            writer.Write(path);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { Log.Error("Projet non transmis", e); }
    }

    public static async void Listen(Action<string> open, string? name = null)
    {
        while (true)
            try
            {
                using var pipe = new NamedPipeServerStream(name ?? Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                using var limit = new CancellationTokenSource(Patience);
                using var reader = new StreamReader(pipe);
                var path = new char[MaxPath];
                int length = await reader.ReadBlockAsync(path, limit.Token).ConfigureAwait(false);
                if (length > 0) open(new string(path, 0, length));
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                Log.Error("Réception d'un projet", e);
                await Task.Delay(Patience).ConfigureAwait(false); // nom déjà pris : sans pause, la boucle tournerait à vide
            }
    }
}
