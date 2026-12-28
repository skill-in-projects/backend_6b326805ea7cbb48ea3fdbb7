using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Backend.Controllers;

[ApiController]
[Route("api/hostdesk")]
public class HostDeskController : ControllerBase
{
    private readonly HostDeskStore _store;

    public HostDeskController(HostDeskStore store) => _store = store;

    // GET api/hostdesk/today
    [HttpGet("today")]
    public async Task<ActionResult<IEnumerable<CheckInDto>>> Today()
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT s.id, s.guest_name, f.id, f.name, s.check_out, COALESCE(f.cleaned_on = CURRENT_DATE, false)
            FROM public.hd_stays s
            JOIN public.hd_flats f ON f.id = s.flat_id
            WHERE s.check_in = CURRENT_DATE
            ORDER BY f.name", conn);
        var list = new List<CheckInDto>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new CheckInDto(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetFieldValue<DateOnly>(4),
                reader.GetBoolean(5)));
        }
        return list;
    }

    // GET api/hostdesk/flats
    [HttpGet("flats")]
    public async Task<ActionResult<IEnumerable<FlatDto>>> Flats()
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, name, COALESCE(cleaned_on = CURRENT_DATE, false)
            FROM public.hd_flats
            ORDER BY id", conn);
        var list = new List<FlatDto>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            list.Add(new FlatDto(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2)));
        return list;
    }

    // POST api/hostdesk/flats/{id}/cleaned
    [HttpPost("flats/{id:int}/cleaned")]
    public async Task<ActionResult<FlatDto>> MarkCleaned(int id)
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE public.hd_flats SET cleaned_on = CURRENT_DATE
            WHERE id = @id
            RETURNING id, name, true", conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return NotFound(new { error = "Flat not found." });
        return new FlatDto(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2));
    }

    // GET api/hostdesk/templates
    [HttpGet("templates")]
    public ActionResult<IEnumerable<TemplateDto>> Templates() => Ok(HostDeskStore.Templates);

    // GET api/hostdesk/managers
    [HttpGet("managers")]
    public async Task<ActionResult<IEnumerable<ManagerDto>>> Managers()
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT id, name FROM public.hd_managers ORDER BY id", conn);
        var list = new List<ManagerDto>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            list.Add(new ManagerDto(reader.GetInt32(0), reader.GetString(1)));
        return list;
    }
}
