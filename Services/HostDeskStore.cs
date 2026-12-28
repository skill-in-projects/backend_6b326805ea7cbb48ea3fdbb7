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
        WHERE NOT EXISTS (SELECT 1 FROM public.hd_stays);";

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
