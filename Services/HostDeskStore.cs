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
        CREATE TABLE IF NOT EXISTS public.hd_events (
            id serial PRIMARY KEY,
            manager_id integer NOT NULL REFERENCES public.hd_managers (id),
            action text NOT NULL,
            message_id integer REFERENCES public.hd_messages (id),
            is_practice boolean NOT NULL DEFAULT false,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        INSERT INTO public.hd_events (manager_id, action, created_at, is_practice)
        SELECT v.mgr, v.action, now() - make_interval(hours => v.hours_ago), true
        FROM (VALUES
            (1, 'opened', 30), (1, 'picked_template', 29), (1, 'edited', 28), (1, 'sent', 27),
            (1, 'opened', 20), (1, 'picked_template', 19), (1, 'sent', 18),
            (1, 'opened', 10), (1, 'picked_template', 9), (1, 'sent', 8),
            (2, 'opened', 26), (2, 'left_without_sending', 25), (2, 'opened', 15), (2, 'left_without_sending', 14),
            (2, 'opened', 6), (2, 'left_without_sending', 5), (2, 'opened', 2), (2, 'left_without_sending', 1),
            (3, 'opened', 24), (3, 'picked_template', 23), (3, 'sent', 22),
            (3, 'opened', 12), (3, 'picked_template', 11), (3, 'sent', 10),
            (4, 'opened', 9), (4, 'left_without_sending', 8),
            (5, 'opened', 4),
            (6, 'opened', 21), (6, 'picked_template', 20), (6, 'edited', 19), (6, 'sent', 18),
            (6, 'opened', 7), (6, 'left_without_sending', 6)
        ) AS v (mgr, action, hours_ago)
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_events);
        CREATE TABLE IF NOT EXISTS public.hd_usage_rules (
            id serial PRIMARY KEY,
            name text NOT NULL,
            actions text[] NOT NULL,
            is_active boolean NOT NULL DEFAULT false
        );
        INSERT INTO public.hd_usage_rules (name, actions, is_active)
        VALUES
            ('Any action', ARRAY['opened', 'picked_template', 'edited', 'sent', 'left_without_sending']::text[], true),
            ('Opened a message', ARRAY['opened']::text[], false),
            ('Sent a message', ARRAY['sent']::text[], false),
            ('Picked a template or sent', ARRAY['picked_template', 'sent']::text[], false)
        ;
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

    // Saves one raw action (who, what, when, which message). No message text or guest names are stored here.
    public static async Task RecordEventAsync(NpgsqlConnection conn, int managerId, string action, int messageId)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO public.hd_events (manager_id, action, message_id)
            VALUES (@manager, @action, @message)", conn);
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
            await using var cmd = new NpgsqlCommand(SchemaSql, conn);
            await cmd.ExecuteNonQueryAsync();
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
