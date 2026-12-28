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

    // GET api/hostdesk/messages
    [HttpGet("messages")]
    public async Task<ActionResult<IEnumerable<MessageDto>>> Messages()
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT m.id, s.guest_name, f.name, m.body, m.sent_at
            FROM public.hd_messages m
            JOIN public.hd_stays s ON s.id = m.stay_id
            JOIN public.hd_flats f ON f.id = s.flat_id
            ORDER BY m.sent_at DESC
            LIMIT 20", conn);
        var list = new List<MessageDto>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new MessageDto(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetDateTime(4)));
        }
        return list;
    }

    // POST api/hostdesk/messages
    [HttpPost("messages")]
    public async Task<ActionResult<MessageDto>> SendMessage([FromBody] SendMessageRequest request)
    {
        var template = HostDeskStore.Templates.FirstOrDefault(t => t.Key == request.TemplateKey);
        if (template is null)
            return BadRequest(new { error = "Unknown message template." });

        await using var conn = await _store.OpenAsync();

        string guestName;
        string flatName;
        await using (var find = new NpgsqlCommand(@"
            SELECT s.guest_name, f.name
            FROM public.hd_stays s
            JOIN public.hd_flats f ON f.id = s.flat_id
            WHERE s.id = @id", conn))
        {
            find.Parameters.AddWithValue("id", request.StayId);
            await using var found = await find.ExecuteReaderAsync();
            if (!await found.ReadAsync())
                return NotFound(new { error = "Check-in not found." });
            guestName = found.GetString(0);
            flatName = found.GetString(1);
        }

        var body = template.Body.Replace("{guest}", guestName).Replace("{flat}", flatName);

        await using var insert = new NpgsqlCommand(@"
            INSERT INTO public.hd_messages (stay_id, template_key, body)
            VALUES (@stay, @key, @body)
            RETURNING id, sent_at", conn);
        insert.Parameters.AddWithValue("stay", request.StayId);
        insert.Parameters.AddWithValue("key", template.Key);
        insert.Parameters.AddWithValue("body", body);
        await using var inserted = await insert.ExecuteReaderAsync();
        await inserted.ReadAsync();
        return new MessageDto(inserted.GetInt32(0), guestName, flatName, body, inserted.GetDateTime(1));
    }
}
