using System.Globalization;
using Tx.Core;
using Tx.Core.Data;
using Tx.Core.Generator;

namespace Tx.Server;

public sealed record StaffDto(int Id, string Name, string Email, string Job, string Password, string[] Locations, string[] DataTypes);

public sealed record StaffUpdate(string Name, string Email, string Job, string Password, string[] Locations, string[] DataTypes);

/// <summary>The generated staff users, for the admin's Users screen.</summary>
public sealed class StaffService
{
    private readonly IDb _db;
    private readonly CompanyClock _clock;

    public StaffService(IDb db, CompanyClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<List<StaffDto>> ListAsync()
    {
        var rows = await _db.QueryAsync(
            "select u.id::text, u.name, u.email, u.job, u.password, " +
            "coalesce((select string_agg(l.code, ',' order by l.id) from public.staff_user_locations ul join public.locations l on l.id = ul.location_id where ul.user_id = u.id), ''), " +
            "coalesce((select string_agg(d.data_type, ',' order by d.data_type) from public.staff_user_data_types d where d.user_id = u.id), '') " +
            "from public.staff_users u order by u.id");
        return rows.Select(r => new StaffDto(
            int.Parse(r[0]!, CultureInfo.InvariantCulture), r[1]!, r[2]!, r[3]!, r[4]!,
            Split(r[5]), Split(r[6]))).ToList();
    }

    private static string[] Split(string? s) => string.IsNullOrEmpty(s) ? Array.Empty<string>() : s.Split(',');

    public async Task<string?> UpdateAsync(int id, StaffUpdate u)
    {
        var name = (u.Name ?? "").Trim();
        var email = (u.Email ?? "").Trim();
        var password = u.Password ?? "";
        if (name.Length == 0) return "Enter a name.";
        if (!AdminAccounts.IsEmail(email)) return "Enter a valid email.";
        if (!Engine.Jobs.Contains(u.Job)) return "Pick a job.";
        if (password.Length < 6) return "Use a password of at least 6 characters.";
        if (u.Locations == null || u.Locations.Length == 0 || u.DataTypes == null || u.DataTypes.Length == 0)
        {
            return "Pick at least one location and one data type.";
        }
        if (u.DataTypes.Any(d => !Engine.DataTypes.Contains(d))) return "Unknown data type.";

        var locations = (await _db.QueryAsync("select l.code, l.id::text from public.locations l"))
            .ToDictionary(r => r[0]!, r => r[1]!);
        if (u.Locations.Any(l => !locations.ContainsKey(l))) return "Unknown location.";

        var current = await _db.QueryAsync("select u.password from public.staff_users u where u.id = @id", new Args { ["id"] = id });
        if (current.Count == 0) return "That user no longer exists.";
        if (await _db.LongAsync("select count(*)::text from public.staff_users u where lower(u.email) = lower(@e) and u.id <> @id",
                new Args { ["e"] = email, ["id"] = id }) > 0)
        {
            return "That email is already used by another user.";
        }

        bool passwordChanged = current[0][0] != password;
        var batch = new SqlBatch()
            .Add("update public.staff_users set name = @name, email = @email, job = @job, password = @pw" +
                 (passwordChanged ? ", password_hash = crypt(@pw, gen_salt('bf', 8))" : "") + " where id = @id",
                new Args { ["name"] = name, ["email"] = email, ["job"] = u.Job, ["pw"] = password, ["id"] = id })
            .Add("delete from public.staff_user_locations where user_id = @id", new Args { ["id"] = id })
            .Add("delete from public.staff_user_data_types where user_id = @id", new Args { ["id"] = id });
        batch.AddCopy("public.staff_user_locations", new[] { "user_id", "location_id" },
            u.Locations.Distinct().Select(l => new string?[] { CopyText.Num(id), locations[l] }).ToList());
        batch.AddCopy("public.staff_user_data_types", new[] { "user_id", "data_type" },
            u.DataTypes.Distinct().Select(d => new string?[] { CopyText.Num(id), d }).ToList());
        batch.Add("insert into public.change_log (changed_at, table_name, record_id, action, detail) " +
                  "values (@at::timestamptz, 'staff_users', @rec, 'Update', @detail)",
            new Args
            {
                ["at"] = _clock.Ts(_clock.NowLocal()),
                ["rec"] = "U-" + id,
                ["detail"] = $"edited by admin: {u.Job}, {string.Join(",", u.Locations)}, {string.Join(", ", u.DataTypes)}" + (passwordChanged ? ", new password" : ""),
            });
        await _db.RunBatchAsync(batch);
        return null;
    }
}
