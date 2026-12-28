using Backend.Models;
using Npgsql;

namespace Backend.Services;

/// <summary>
/// Opens database connections for Host Desk and creates its tables (and a few sample rows) the first time they are needed.
/// </summary>
public class HostDeskStore
{
    public static readonly IReadOnlyList<TemplateDto> Templates =
    [
        new("arrival", "Arrival instructions", "Hi {guest}, welcome to {flat}! The key is in the lockbox by the door. Check-in is from 15:00."),
        new("checkout", "Check-out reminder", "Hi {guest}, a friendly reminder that check-out from {flat} is at 11:00. Thank you for staying with us."),
        new("wifi", "Wi-Fi details", "Hi {guest}, the Wi-Fi details for {flat} are on the card by the TV. Let us know if you need anything.")
    ];

    // Practice messages for the Usage page: 8 managers in 4 accounts. Each one is a message with its own id.
    // The outcome says how it closed: "sent", "left_without_sending", or null when it was only opened.
    private static readonly (string Manager, string? Template, bool Edited, string? Outcome)[] PracticeMessages =
    [
        ("Ana Levi", "arrival", false, "sent"),
        ("Ana Levi", "checkout", true, "sent"),
        ("Ana Levi", "wifi", false, "sent"),
        ("Ben Carter", null, false, "left_without_sending"),
        ("Ben Carter", null, false, "left_without_sending"),
        ("Dana Kroll", "checkout", false, "left_without_sending"),
        ("Dana Kroll", "checkout", true, "left_without_sending"),
        ("Eli Stone", null, false, null),
        ("Chen Wu", "arrival", true, "sent"),
        ("Chen Wu", "wifi", false, "left_without_sending"),
        ("Fay Moreau", "arrival", true, "sent"),
        ("Fay Moreau", null, false, "left_without_sending"),
        ("Hila Ron", null, false, "left_without_sending"),
    ];

    // Older practice messages, with how many days ago they were sent, covering 8 weeks.
    // Seaside keeps sending. Lighthouse sends in the last week. Old Town is a seasonal one-flat host: busy 3 to 4 weeks
    // ago, quiet since. Harbour Homes was active 9 to 11 days ago, then stopped.
    private static readonly (int DaysAgo, string Manager, string? Template, bool Edited, string? Outcome)[] PracticeHistory =
    [
        (1, "Ana Levi", "arrival", false, "sent"),
        (4, "Ana Levi", "checkout", true, "sent"),
        (8, "Ana Levi", "wifi", false, "sent"),
        (11, "Ana Levi", "arrival", true, "sent"),
        (15, "Ana Levi", "checkout", false, "sent"),
        (18, "Ana Levi", "wifi", true, "sent"),
        (22, "Ana Levi", "arrival", false, "sent"),
        (25, "Ana Levi", "checkout", false, "sent"),
        (2, "Fay Moreau", "checkout", false, "sent"),
        (5, "Fay Moreau", "arrival", false, "sent"),
        (24, "Chen Wu", "arrival", false, "sent"),
        (26, "Chen Wu", "arrival", false, "sent"),
        (50, "Chen Wu", "wifi", false, "sent"),
        (52, "Chen Wu", "wifi", false, "sent"),
        (9, "Hila Ron", "wifi", false, "sent"),
        (11, "Hila Ron", "wifi", false, "sent"),
    ];

    private const string SchemaSql = @"
        CREATE TABLE IF NOT EXISTS public.hd_flats (
            id serial PRIMARY KEY,
            name text NOT NULL,
            cleaned_on date
        );
        CREATE TABLE IF NOT EXISTS public.hd_stays (
            id serial PRIMARY KEY,
            flat_id integer NOT NULL REFERENCES public.hd_flats (id),
            guest_name text NOT NULL,
            check_in date NOT NULL,
            check_out date NOT NULL
        );
        CREATE TABLE IF NOT EXISTS public.hd_messages (
            id serial PRIMARY KEY,
            stay_id integer NOT NULL REFERENCES public.hd_stays (id),
            template_key text NOT NULL,
            body text NOT NULL,
            sent_at timestamptz NOT NULL DEFAULT now()
        );
        INSERT INTO public.hd_flats (name)
        SELECT v.name FROM (VALUES ('Harbour Flat 1'), ('Old Town Studio'), ('Lighthouse Loft')) AS v (name)
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_flats);
        INSERT INTO public.hd_stays (flat_id, guest_name, check_in, check_out)
        SELECT f.id, v.guest, CURRENT_DATE + v.start_day, CURRENT_DATE + v.end_day
        FROM (VALUES ('Harbour Flat 1', 'Maya Cohen', 0, 3), ('Old Town Studio', 'Liam Brooks', 0, 2), ('Lighthouse Loft', 'Sofia Rossi', 1, 5)) AS v (flat, guest, start_day, end_day)
        JOIN public.hd_flats f ON f.name = v.flat
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_stays);
        CREATE TABLE IF NOT EXISTS public.hd_managers (
            id serial PRIMARY KEY,
            name text NOT NULL
        );
        INSERT INTO public.hd_managers (name)
        SELECT v.name FROM (VALUES ('Ana Levi'), ('Ben Carter'), ('Chen Wu'), ('Dana Kroll'), ('Eli Stone'), ('Fay Moreau')) AS v (name)
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_managers);
        ALTER TABLE public.hd_messages ADD COLUMN IF NOT EXISTS status text NOT NULL DEFAULT 'sent';
        ALTER TABLE public.hd_messages ADD COLUMN IF NOT EXISTS manager_id integer REFERENCES public.hd_managers (id);
        CREATE TABLE IF NOT EXISTS public.hd_accounts (
            id serial PRIMARY KEY,
            name text NOT NULL
        );
        INSERT INTO public.hd_accounts (name)
        SELECT v.name FROM (VALUES ('Seaside Rentals'), ('Old Town Stays'), ('Lighthouse Co'), ('Harbour Homes')) AS v (name)
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_accounts);
        ALTER TABLE public.hd_managers ADD COLUMN IF NOT EXISTS account_id integer REFERENCES public.hd_accounts (id);
        INSERT INTO public.hd_managers (name)
        SELECT v.name FROM (VALUES ('Gil Amar'), ('Hila Ron')) AS v (name)
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_managers m WHERE m.name = v.name);
        UPDATE public.hd_managers m SET account_id = a.id
        FROM (VALUES ('Ana Levi', 'Seaside Rentals'), ('Ben Carter', 'Seaside Rentals'), ('Dana Kroll', 'Seaside Rentals'),
                     ('Eli Stone', 'Seaside Rentals'), ('Gil Amar', 'Seaside Rentals'), ('Chen Wu', 'Old Town Stays'),
                     ('Fay Moreau', 'Lighthouse Co'), ('Hila Ron', 'Harbour Homes')) AS v (name, account)
        JOIN public.hd_accounts a ON a.name = v.account
        WHERE m.name = v.name AND m.account_id IS NULL;
        CREATE TABLE IF NOT EXISTS public.hd_events (
            id serial PRIMARY KEY,
            manager_id integer NOT NULL REFERENCES public.hd_managers (id),
            action text NOT NULL,
            message_id integer REFERENCES public.hd_messages (id),
            is_practice boolean NOT NULL DEFAULT false,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        ALTER TABLE public.hd_events ADD COLUMN IF NOT EXISTS account_id integer REFERENCES public.hd_accounts (id);
        ALTER TABLE public.hd_events ADD COLUMN IF NOT EXISTS template_key text;
        UPDATE public.hd_events e SET account_id = m.account_id
        FROM public.hd_managers m
        WHERE m.id = e.manager_id AND e.account_id IS NULL;
        UPDATE public.hd_events e SET template_key = NULLIF(msg.template_key, '')
        FROM public.hd_messages msg
        WHERE msg.id = e.message_id AND e.template_key IS NULL AND e.action <> 'opened';
        CREATE TABLE IF NOT EXISTS public.hd_usage_rules (
            id serial PRIMARY KEY,
            name text NOT NULL,
            actions text[] NOT NULL,
            is_active boolean NOT NULL DEFAULT false
        );
        DELETE FROM public.hd_usage_rules r USING public.hd_usage_rules k
        WHERE r.name = k.name AND r.id > k.id;
        INSERT INTO public.hd_usage_rules (name, actions, is_active)
        SELECT v.name, v.actions, v.is_active
        FROM (VALUES
            ('Any action', ARRAY['opened', 'picked_template', 'edited', 'sent', 'left_without_sending']::text[], true),
            ('Opened a message', ARRAY['opened']::text[], false),
            ('Sent a message', ARRAY['sent']::text[], false),
            ('Picked a template or sent', ARRAY['picked_template', 'sent']::text[], false)
        ) AS v (name, actions, is_active)
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_usage_rules);
        ";

    private readonly string _connectionString;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private bool _schemaReady;

    public HostDeskStore(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Database connection string not found");
    }

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(_connectionString);
        try
        {
            await conn.OpenAsync();
            if (!_schemaReady)
                await EnsureSchemaAsync(conn);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    // Saves one raw action: who, what, when, which message, and the manager's account and the message's template.
    // No message text or guest names are stored here.
    public static async Task RecordEventAsync(NpgsqlConnection conn, int managerId, string action, int messageId)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO public.hd_events (manager_id, action, message_id, account_id, template_key)
            VALUES (@manager, @action, @message,
                    (SELECT account_id FROM public.hd_managers WHERE id = @manager),
                    (SELECT NULLIF(template_key, '') FROM public.hd_messages WHERE id = @message))", conn);
        cmd.Parameters.AddWithValue("manager", managerId);
        cmd.Parameters.AddWithValue("action", action);
        cmd.Parameters.AddWithValue("message", messageId);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task EnsureSchemaAsync(NpgsqlConnection conn)
    {
        await _schemaLock.WaitAsync();
        try
        {
            if (_schemaReady) return;
            await using (var cmd = new NpgsqlCommand(SchemaSql, conn))
                await cmd.ExecuteNonQueryAsync();
            await SeedPracticeMessagesAsync(conn);
            await SeedPracticeHistoryAsync(conn);
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    // Writes the practice messages and their actions once. Practice messages get the status "practice", so they
    // stay out of Recent messages.
    private static async Task SeedPracticeMessagesAsync(NpgsqlConnection conn)
    {
        await using (var check = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM public.hd_events WHERE is_practice AND message_id IS NOT NULL)", conn))
        {
            if ((bool)(await check.ExecuteScalarAsync())!)
                return;
        }

        await using (var clear = new NpgsqlCommand("DELETE FROM public.hd_events WHERE is_practice AND message_id IS NULL", conn))
            await clear.ExecuteNonQueryAsync();

        int stayId;
        await using (var stay = new NpgsqlCommand("SELECT id FROM public.hd_stays ORDER BY id LIMIT 1", conn))
            stayId = (int)(await stay.ExecuteScalarAsync())!;

        var start = DateTime.UtcNow.AddMinutes(-30 * PracticeMessages.Length);
        for (var i = 0; i < PracticeMessages.Length; i++)
        {
            var (manager, templateKey, edited, outcome) = PracticeMessages[i];
            await InsertPracticeMessageAsync(conn, stayId, manager, templateKey, edited, outcome, start.AddMinutes(30 * i));
        }

    }

    // The history covers 8 weeks, so the Active accounts panel has older activity to compare. Written once.
    private static async Task SeedPracticeHistoryAsync(NpgsqlConnection conn)
    {
        await using (var check = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM public.hd_events WHERE is_practice AND created_at < now() - interval '2 days')", conn))
        {
            if ((bool)(await check.ExecuteScalarAsync())!)
                return;
        }

        int stayId;
        await using (var stay = new NpgsqlCommand("SELECT id FROM public.hd_stays ORDER BY id LIMIT 1", conn))
            stayId = (int)(await stay.ExecuteScalarAsync())!;

        var now = DateTime.UtcNow;
        foreach (var (daysAgo, manager, templateKey, edited, outcome) in PracticeHistory)
            await InsertPracticeMessageAsync(conn, stayId, manager, templateKey, edited, outcome, now.AddDays(-daysAgo));
    }

    // Writes one practice message and the actions it went through, starting at "opened".
    private static async Task InsertPracticeMessageAsync(NpgsqlConnection conn, int stayId, string manager, string? templateKey, bool edited, string? outcome, DateTime opened)
    {
        var template = Templates.FirstOrDefault(t => t.Key == templateKey);

        int messageId;
        await using (var insert = new NpgsqlCommand(@"
            INSERT INTO public.hd_messages (stay_id, template_key, body, status, manager_id, sent_at)
            VALUES (@stay, @template, @body, 'practice', (SELECT id FROM public.hd_managers WHERE name = @manager), @at)
            RETURNING id", conn))
        {
            insert.Parameters.AddWithValue("stay", stayId);
            insert.Parameters.AddWithValue("template", template?.Key ?? "");
            insert.Parameters.AddWithValue("body", template?.Body ?? "");
            insert.Parameters.AddWithValue("manager", manager);
            insert.Parameters.AddWithValue("at", opened);
            messageId = (int)(await insert.ExecuteScalarAsync())!;
        }

        var steps = new List<(string Action, DateTime At)> { ("opened", opened) };
        if (template is not null) steps.Add(("picked_template", opened.AddMinutes(1)));
        if (edited) steps.Add(("edited", opened.AddMinutes(2)));
        if (outcome is not null) steps.Add((outcome, opened.AddMinutes(3)));

        foreach (var (action, at) in steps)
        {
            var eventTemplate = action == "opened" ? null : template?.Key;
            await using var record = new NpgsqlCommand(@"
                INSERT INTO public.hd_events (manager_id, action, message_id, account_id, template_key, is_practice, created_at)
                VALUES ((SELECT id FROM public.hd_managers WHERE name = @manager), @action, @message,
                        (SELECT account_id FROM public.hd_managers WHERE name = @manager),
                        @template, true, @at)", conn);
            record.Parameters.AddWithValue("manager", manager);
            record.Parameters.AddWithValue("action", action);
            record.Parameters.AddWithValue("message", messageId);
            record.Parameters.AddWithValue("template", (object?)eventTemplate ?? DBNull.Value);
            record.Parameters.AddWithValue("at", at);
            await record.ExecuteNonQueryAsync();
        }
    }
}
