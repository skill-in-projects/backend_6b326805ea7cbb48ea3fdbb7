using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Backend.Controllers;

[ApiController]
[Route("api/hostdesk/messages")]
public class MessagesController : ControllerBase
{
    private readonly HostDeskStore _store;

    public MessagesController(HostDeskStore store) => _store = store;

    // GET api/hostdesk/messages
    [HttpGet]
    public async Task<ActionResult<IEnumerable<MessageDto>>> Recent()
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT m.id, s.guest_name, f.name, m.body, m.sent_at
            FROM public.hd_messages m
            JOIN public.hd_stays s ON s.id = m.stay_id
            JOIN public.hd_flats f ON f.id = s.flat_id
            WHERE m.status = 'sent'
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

    // POST api/hostdesk/messages/open: the manager opens a guest message (creates a draft)
    [HttpPost("open")]
    public async Task<ActionResult<DraftDto>> Open([FromBody] OpenMessageRequest request)
    {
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

        int messageId;
        await using (var insert = new NpgsqlCommand(@"
            INSERT INTO public.hd_messages (stay_id, template_key, body, status, manager_id)
            VALUES (@stay, '', '', 'draft', @manager)
            RETURNING id", conn))
        {
            insert.Parameters.AddWithValue("stay", request.StayId);
            insert.Parameters.AddWithValue("manager", request.ManagerId);
            messageId = (int)(await insert.ExecuteScalarAsync())!;
        }

        await HostDeskStore.RecordEventAsync(conn, request.ManagerId, "opened", messageId);
        return new DraftDto(messageId, guestName, flatName, "", "draft");
    }

    // POST api/hostdesk/messages/{id}/template: the manager picks a template
    [HttpPost("{id:int}/template")]
    public async Task<ActionResult<DraftDto>> PickTemplate(int id, [FromBody] MessageActionRequest request)
    {
        var template = HostDeskStore.Templates.FirstOrDefault(t => t.Key == request.TemplateKey);
        if (template is null)
            return BadRequest(new { error = "Unknown message template." });

        await using var conn = await _store.OpenAsync();
        var draft = await ReadDraftAsync(conn, id);
        if (draft is null)
            return NotFound(new { error = "Message not found." });
        if (draft.Status != "draft")
            return Conflict(new { error = "This message is already closed." });

        var body = template.Body.Replace("{guest}", draft.GuestName).Replace("{flat}", draft.FlatName);
        await using (var update = new NpgsqlCommand(@"
            UPDATE public.hd_messages SET template_key = @key, body = @body WHERE id = @id", conn))
        {
            update.Parameters.AddWithValue("key", template.Key);
            update.Parameters.AddWithValue("body", body);
            update.Parameters.AddWithValue("id", id);
            await update.ExecuteNonQueryAsync();
        }

        await HostDeskStore.RecordEventAsync(conn, request.ManagerId, "picked_template", id);
        return draft with { Body = body };
    }

    // POST api/hostdesk/messages/{id}/edit: the manager changes the text
    [HttpPost("{id:int}/edit")]
    public async Task<ActionResult<DraftDto>> EditText(int id, [FromBody] MessageActionRequest request)
    {
        var body = request.Body?.Trim() ?? "";
        if (body.Length == 0)
            return BadRequest(new { error = "The message cannot be empty." });

        await using var conn = await _store.OpenAsync();
        var draft = await ReadDraftAsync(conn, id);
        if (draft is null)
            return NotFound(new { error = "Message not found." });
        if (draft.Status != "draft")
            return Conflict(new { error = "This message is already closed." });

        await using (var update = new NpgsqlCommand("UPDATE public.hd_messages SET body = @body WHERE id = @id", conn))
        {
            update.Parameters.AddWithValue("body", body);
            update.Parameters.AddWithValue("id", id);
            await update.ExecuteNonQueryAsync();
        }

        await HostDeskStore.RecordEventAsync(conn, request.ManagerId, "edited", id);
        return draft with { Body = body };
    }

    // POST api/hostdesk/messages/{id}/send: the manager sends the message
    [HttpPost("{id:int}/send")]
    public async Task<ActionResult<DraftDto>> Send(int id, [FromBody] MessageActionRequest request)
    {
        await using var conn = await _store.OpenAsync();
        var draft = await ReadDraftAsync(conn, id);
        if (draft is null)
            return NotFound(new { error = "Message not found." });
        if (draft.Status != "draft")
            return Conflict(new { error = "This message is already closed." });
        if (string.IsNullOrWhiteSpace(draft.Body))
            return BadRequest(new { error = "Pick a template or write the message first." });

        await using (var update = new NpgsqlCommand(@"
            UPDATE public.hd_messages SET status = 'sent', sent_at = now() WHERE id = @id", conn))
        {
            update.Parameters.AddWithValue("id", id);
            await update.ExecuteNonQueryAsync();
        }

        await HostDeskStore.RecordEventAsync(conn, request.ManagerId, "sent", id);
        return draft with { Status = "sent" };
    }

    // POST api/hostdesk/messages/{id}/leave: the manager leaves the message without sending it
    [HttpPost("{id:int}/leave")]
    public async Task<ActionResult<DraftDto>> Leave(int id, [FromBody] MessageActionRequest request)
    {
        await using var conn = await _store.OpenAsync();
        var draft = await ReadDraftAsync(conn, id);
        if (draft is null)
            return NotFound(new { error = "Message not found." });
        if (draft.Status != "draft")
            return Conflict(new { error = "This message is already closed." });

        await using (var update = new NpgsqlCommand("UPDATE public.hd_messages SET status = 'left' WHERE id = @id", conn))
        {
            update.Parameters.AddWithValue("id", id);
            await update.ExecuteNonQueryAsync();
        }

        await HostDeskStore.RecordEventAsync(conn, request.ManagerId, "left_without_sending", id);
        return draft with { Status = "left" };
    }

    private static async Task<DraftDto?> ReadDraftAsync(NpgsqlConnection conn, int id)
    {
        await using var cmd = new NpgsqlCommand(@"
            SELECT m.id, s.guest_name, f.name, m.body, m.status
            FROM public.hd_messages m
            JOIN public.hd_stays s ON s.id = m.stay_id
            JOIN public.hd_flats f ON f.id = s.flat_id
            WHERE m.id = @id", conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;
        return new DraftDto(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4));
    }
}
