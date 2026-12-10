using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Tx.Core;
using Tx.Core.Data;
using Tx.Core.Generator;

namespace Tx.Server;

/// <summary>A business profile as the web app sends it. Settings is the generator settings JSON object.</summary>
public sealed record ProfileForm(string? Name, string? CompanyName, string? CostingMethod, JsonElement? Settings);

public static partial class TxServer
{
    /// <summary>Business profiles: list, create, edit and delete. Seeding picks one; the data keeps it until reset.</summary>
    private static void MapProfiles(RouteGroupBuilder secured)
    {
        secured.MapGet("/profiles", async (IDb db, GeneratorService g) =>
        {
            var profiles = await ProfileStore.ListAsync(db);
            var active = await ProfileStore.ActiveAsync(db);
            return Results.Ok(new
            {
                activeId = active?.Id,
                costingMethods = Costing.Names,
                defaults = JsonNode.Parse(g.Defaults.ToJson()),
                profiles = profiles.Select(p => ProfileDto(p, active?.Id == p.Id)),
            });
        });

        secured.MapPost("/profiles", async (IDb db, GeneratorService g, ProfileForm body) =>
        {
            var (profile, error) = FromForm(body, g.Defaults);
            if (error != null) return Results.BadRequest(new { error });
            if (await NameTakenAsync(db, profile!.Name, null)) return Results.BadRequest(new { error = $"There's already a profile named '{profile.Name}'." });
            await ProfileStore.CreateAsync(db, profile);
            return Results.Ok(ProfileDto(profile, false));
        });

        secured.MapPut("/profiles/{id:int}", async (IDb db, GeneratorService g, int id, ProfileForm body) =>
        {
            var saved = await ProfileStore.GetAsync(db, id);
            if (saved == null) return Results.NotFound(new { error = "No such profile." });
            var (profile, error) = FromForm(body, g.Defaults);
            if (error != null) return Results.BadRequest(new { error });
            profile!.Id = id;
            if (await NameTakenAsync(db, profile.Name, id)) return Results.BadRequest(new { error = $"There's already a profile named '{profile.Name}'." });

            var active = await ProfileStore.ActiveAsync(db);
            if (active?.Id == id)
            {
                // The data was generated with this profile: its costing and clock can't change underneath it.
                if (profile.Costing != saved.Costing)
                {
                    return Results.BadRequest(new { error = "The current data uses this profile, so its costing method can't change. Reset first, or create a new profile." });
                }
                if (profile.Settings.TimeZone != saved.Settings.TimeZone)
                {
                    return Results.BadRequest(new { error = "The current data uses this profile, so its time zone can't change. Reset first, or create a new profile." });
                }
                if (g.IsActive) return Results.BadRequest(new { error = "Stop the generator before editing the profile it is using." });
            }
            await ProfileStore.UpdateAsync(db, profile);
            if (active?.Id == id)
            {
                await db.ExecuteAsync("update public.company set name = @name, profile_name = @profile where id = 1",
                    new Args { ["name"] = profile.CompanyName, ["profile"] = profile.Name });
            }
            return Results.Ok(ProfileDto(profile, active?.Id == id));
        });

        secured.MapDelete("/profiles/{id:int}", async (IDb db, int id) =>
        {
            var active = await ProfileStore.ActiveAsync(db);
            if (active?.Id == id) return Results.BadRequest(new { error = "The current data uses this profile. Reset first to delete it." });
            await ProfileStore.DeleteAsync(db, id);
            return Results.Ok();
        });
    }

    private static object ProfileDto(BusinessProfile p, bool inUse) => new
    {
        id = p.Id,
        name = p.Name,
        companyName = p.CompanyName,
        costingMethod = Costing.Name(p.Costing),
        settings = JsonNode.Parse(p.Settings.ToJson()),
        inUse,
    };

    private static async Task<bool> NameTakenAsync(IDb db, string name, int? exceptId)
        => await db.LongAsync("select count(*)::text from app.business_profiles where lower(name) = lower(@name) and id <> @id",
            new Args { ["name"] = name, ["id"] = exceptId ?? 0 }) > 0;

    private static (BusinessProfile? Profile, string? Error) FromForm(ProfileForm f, GeneratorSettings defaults)
    {
        var name = (f.Name ?? "").Trim();
        var company = (f.CompanyName ?? "").Trim();
        if (name.Length == 0) return (null, "Enter a name for the profile.");
        if (name.Length > 100) return (null, "Keep the profile name under 100 characters.");
        if (company.Length == 0) return (null, "Enter the company name.");
        if (company.Length > 200) return (null, "Keep the company name under 200 characters.");
        if (!Costing.TryParse(f.CostingMethod, out var costing)) return (null, "Pick a costing method: Moving average, FIFO or LIFO.");

        GeneratorSettings settings;
        try
        {
            settings = f.Settings is { ValueKind: JsonValueKind.Object } s ? GeneratorSettings.FromJson(s.GetRawText()) : defaults.Clone();
        }
        catch (JsonException ex)
        {
            return (null, "The generator settings aren't valid: " + ex.Message);
        }
        if (!CompanyClock.IsKnown(settings.TimeZone)) return (null, $"Unknown time zone '{settings.TimeZone}'. Use a name like America/Chicago.");
        if (settings.CustomerCap < 1) return (null, "The customer limit must be at least 1.");
        if (settings.VendorCap < 1) return (null, "The vendor limit must be at least 1.");
        if (settings.DefaultRate is < 0 or > GeneratorService.MaxRate) return (null, $"The default rate must be from 0 to {GeneratorService.MaxRate}.");
        foreach (var (job, n) in settings.StaffCounts)
        {
            if (n is < 0 or > 500) return (null, $"Enter a number of {job} users from 0 to 500.");
        }
        return (new BusinessProfile { Name = name, CompanyName = company, Costing = costing, Settings = settings }, null);
    }
}
