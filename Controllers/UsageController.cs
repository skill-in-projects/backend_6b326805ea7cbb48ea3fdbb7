using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Backend.Controllers;

[ApiController]
[Route("api/hostdesk/usage")]
public class UsageController : ControllerBase
{
    private readonly HostDeskStore _store;

    public UsageController(HostDeskStore store) => _store = store;

    // GET api/hostdesk/usage: people and uses for the rule that is switched on
    [HttpGet]
    public async Task<ActionResult<UsageDto>> Get() => await LoadAsync();

    // POST api/hostdesk/usage/rules/{id}/activate: switch which rule counts as a use
    [HttpPost("rules/{id:int}/activate")]
    public async Task<ActionResult<UsageDto>> Activate(int id)
    {
        await using var conn = await _store.OpenAsync();
        await using var cmd = new NpgsqlCommand("UPDATE public.hd_usage_rules SET is_active = (id = @id)", conn);
        cmd.Parameters.AddWithValue("id", id);
        if (await cmd.ExecuteNonQueryAsync() == 0)
            return NotFound(new { error = "Rule not found." });
        return await LoadAsync();
    }

    private async Task<UsageDto> LoadAsync()
    {
        await using var conn = await _store.OpenAsync();

        var rules = new List<RuleDto>();
        await using (var ruleCmd = new NpgsqlCommand("SELECT id, name, actions, is_active FROM public.hd_usage_rules ORDER BY id", conn))
        await using (var reader = await ruleCmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                rules.Add(new RuleDto(reader.GetInt32(0), reader.GetString(1), reader.GetFieldValue<string[]>(2), reader.GetBoolean(3)));
        }

        var activeActions = rules.FirstOrDefault(r => r.IsActive)?.Actions ?? [];

        var managers = new List<ManagerUsageDto>();
        await using (var usageCmd = new NpgsqlCommand(@"
            SELECT m.id, m.name,
                   COUNT(e.id) FILTER (WHERE e.action = ANY(@actions)),
                   MAX(e.created_at) FILTER (WHERE e.action = ANY(@actions))
            FROM public.hd_managers m
            LEFT JOIN public.hd_events e ON e.manager_id = m.id
            GROUP BY m.id, m.name
            ORDER BY 3 DESC, m.name", conn))
        {
            usageCmd.Parameters.AddWithValue("actions", activeActions);
            await using var reader = await usageCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                managers.Add(new ManagerUsageDto(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    (int)reader.GetInt64(2),
                    reader.IsDBNull(3) ? null : reader.GetDateTime(3)));
            }
        }

        bool practiceData;
        await using (var practiceCmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM public.hd_events WHERE is_practice)", conn))
            practiceData = (bool)(await practiceCmd.ExecuteScalarAsync())!;

        return new UsageDto(
            rules,
            managers.Count(m => m.Uses > 0),
            managers.Sum(m => m.Uses),
            practiceData,
            managers);
    }
}
