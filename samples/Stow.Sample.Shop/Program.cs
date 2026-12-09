using Stow.Client;
using Stow.Sample.Shop;
using Stow.Sample.Shop.Data;
using Stow.Server.Local;

// The shop sample (spec 012): an application on the .NET client. With no arguments it hosts a local server, sets the
// shop up, seeds it, runs the tour, and keeps the server running for the Explorer until Ctrl+C.

var options = Options.Parse(args);
if (options is null)
{
    return 2;
}

StowLocal? local = null;
try
{
    string connectionString;
    if (options.Server is null)
    {
        if (PortInUse(options.Port))
        {
            Console.Error.WriteLine($"Port {options.Port} is in use, most likely by an earlier run of this sample that is still serving the Explorer. Stop it, or pass --port <n>.");
            return 2;
        }

        local = await StowLocal.StartAsync(new StowLocalOptions { Port = options.Port, EnableExplorer = true });
        connectionString = $"Server={local.ApiUri};Token={local.AdminToken}";
        Console.WriteLine($"Hosting a local StowDB at {local.ApiUri}");
        DevHandoff.Write(local.ApiUri.ToString().TrimEnd('/'), local.AdminToken);   // the Explorer connects from this, in development
    }
    else
    {
        connectionString = $"Server={options.Server};Token={options.Token}";
    }

    var data = new ShopData(options.Size, options.Seed);
    Console.WriteLine($"Shop: database '{options.Database}', size {options.Size.Name} "
        + $"({data.Customers.Count:N0} customers, {data.Products.Count:N0} products, {data.Orders.Count:N0} orders, {data.Reviews.Count:N0} reviews), seed {options.Seed}");
    Console.WriteLine();

    await using var client = StowClient.FromConnectionString(connectionString);
    var shop = await Setup.RunAsync(client, options.Database, options.Recreate, Console.Out);
    await new Tour(shop, data, Console.Out).RunAsync();

    if (local is not null)
    {
        Console.WriteLine();
        Console.WriteLine($"The server keeps running for the Explorer: {local.ApiUri}  (token {local.AdminToken}). Ctrl+C stops it.");
        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        await stop.Task;
    }

    return 0;
}
catch (TourException e)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine($"The tour stopped: {e.Message}");
    return 1;
}
finally
{
    if (local is not null)
    {
        DevHandoff.Clear();
        await local.DisposeAsync();
    }
}

static bool PortInUse(int port)
{
    try
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        listener.Start();
        listener.Stop();
        return false;
    }
    catch (System.Net.Sockets.SocketException)
    {
        return true;
    }
}

/// <summary>The sample's options (spec 012 R2.4); anything else is refused, listing them.</summary>
internal sealed record Options(string? Server, string? Token, string Database, ShopSize Size, int Seed, bool Recreate, int Port)
{
    private const string Usage = """
        Options:
          --server <url> --token <token>   use a running server instead of hosting one
          --database <name>                default shop
          --size small|medium|large        default medium
          --seed <n>                       default 42
          --recreate                       drop the database first
          --port <n>                       the hosted server's port (default 5500)
        """;

    public static Options? Parse(string[] args)
    {
        string? server = null, token = null, database = "shop";
        var size = ShopSize.Medium;
        var seed = 42;
        var recreate = false;
        var port = 5500;
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            try
            {
                switch (args[i])
                {
                    case "--server": server = Value(); break;
                    case "--token": token = Value(); break;
                    case "--database": database = Value(); break;
                    case "--size": size = ShopSize.Named(Value()) ?? throw new ArgumentException("--size is small, medium or large."); break;
                    case "--seed": seed = int.Parse(Value(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--recreate": recreate = true; break;
                    case "--port": port = int.Parse(Value(), System.Globalization.CultureInfo.InvariantCulture); break;
                    default: throw new ArgumentException($"Unknown option '{args[i]}'.");
                }
            }
            catch (Exception e) when (e is ArgumentException or FormatException)
            {
                Console.Error.WriteLine(e.Message);
                Console.Error.WriteLine(Usage);
                return null;
            }
        }

        if (server is not null && token is null)
        {
            Console.Error.WriteLine("--server needs --token: a running server is reached with a credential.");
            Console.Error.WriteLine(Usage);
            return null;
        }

        return new Options(server, token, database, size, seed, recreate, port);
    }
}
