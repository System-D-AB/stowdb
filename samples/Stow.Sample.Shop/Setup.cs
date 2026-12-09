using Stow.Client;
using Stow.Sample.Shop.Model;

namespace Stow.Sample.Shop;

/// <summary>
/// The database, then the stow_boxes and indexes the model declares (spec 012 R4, spec 013). Repeatable: on a database
/// that agrees with the model, everything is reported present.
/// </summary>
public static class Setup
{
    public static readonly Type[] Model = [typeof(Customer), typeof(Product), typeof(Order), typeof(Review)];

    public static async Task<IStowDatabase> RunAsync(StowClient client, string database, bool recreate, TextWriter output)
    {
        if (recreate)
        {
            var dropped = await client.Admin.DropDatabaseAsync(database);
            output.WriteLine(dropped.IsSuccess ? $"Dropped database '{database}'." : $"No database '{database}' to drop.");
        }

        // Declaring never creates a database (spec 013 R4.3): creating one is this explicit line.
        var created = await client.Admin.CreateDatabaseAsync(database);
        if (!created.IsSuccess && created.Error!.Code != "already_exists")
        {
            throw new TourException($"creating database '{database}' was refused: [{created.Error.Code}] {created.Error.Message}");
        }

        output.WriteLine(created.IsSuccess ? $"Created database '{database}'." : $"Database '{database}' exists.");

        // The model is the definition: one call declares what is missing and reports the rest.
        var shop = client.GetDatabase(database);
        var report = await shop.DeclareAsync(Model, new DeclareOptions { WaitUntilReady = true });
        output.WriteLine();
        output.WriteLine("await shop.DeclareAsync([typeof(Customer), typeof(Product), typeof(Order), typeof(Review)])");
        foreach (var item in report.Items)
        {
            output.WriteLine($"  {item}");
        }

        if (!report.InAgreement)
        {
            throw new TourException("the database does not agree with the model; run with --recreate to start it over");
        }

        return shop;
    }
}

/// <summary>A step did not get what the data says it should: the tour stops, naming the step.</summary>
public sealed class TourException(string message) : Exception(message);
