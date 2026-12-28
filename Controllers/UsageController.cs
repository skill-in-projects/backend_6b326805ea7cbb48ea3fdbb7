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

    // An account counts when at least this many different messages match the rule.
    private const int MinMessagesPerAccount = 2;

    // GET api/hostdesk/usage: people and uses for the rule that is switched on
    [HttpGet]
    public async Task<ActionResult<UsageDto>> Get() => await LoadAsync();

    // GET api/hostdesk/usage/active?days=7: accounts active in the last 7, 14 or 28 days, by size, and the ones that stopped
    [HttpGet("active")]
    public async Task<ActionResult<ActiveAccountsDto>> Active([FromQuery] int days = 7)
    {
        if (days is not (7 or 14 or 28))
            return BadRequest(new { error = "Choose 7, 14 or 28 days." });

        await using var conn = await _store.OpenAsync();
        var rows = new List<(int Id, string Name, int Managers, int Current, int Previous)>();
        await using (var cmd = new NpgsqlCommand(@"
            SELECT a.id, a.name,
                   (SELECT COUNT(*) FROM public.hd_managers mg WHERE mg.account_id = a.id),
                   COUNT(DISTINCT e.message_id) FILTER (WHERE e.action = 'sent' AND e.created_at >= now() - make_interval(days => @days)),
                   COUNT(DISTINCT e.message_id) FILTER (WHERE e.action = 'sent'
                       AND e.created_at >= now() - make_interval(days => @days * 2)
                       AND e.created_at < now() - make_interval(days => @days))
            FROM public.hd_accounts a
            LEFT JOIN public.hd_events e ON e.account_id = a.id
            GROUP BY a.id, a.name
            ORDER BY a.name", conn))
        {
            cmd.Parameters.AddWithValue("days", days);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add((reader.GetInt32(0), reader.GetString(1), (int)reader.GetInt64(2), (int)reader.GetInt64(3), (int)reader.GetInt64(4)));
            }
        }

        var sizeBands = new (string Label, int Min, int Max)[] { ("One manager", 1, 1), ("2 to 4 managers", 2, 4), ("5 or more managers", 5, int.MaxValue) };
        var bySize = sizeBands.Select(band =>
        {
            var inBand = rows.Where(r => r.Managers >= band.Min && r.Managers <= band.Max).ToList();
            return new ActiveSizeDto(band.Label, inBand.Count, inBand.Count(r => r.Current >= MinMessagesPerAccount));
        }).ToList();

        var lapsed = rows
            .Where(r => r.Previous >= MinMessagesPerAccount && r.Current < MinMessagesPerAccount)
            .Select(r => new LapsedAccountDto(r.Id, r.Name))
            .ToList();

        return new ActiveAccountsDto(
            days,
            $"An account is active when at least {MinMessagesPerAccount} different messages were sent in the last {days} days.",
            rows.Count,
            rows.Count(r => r.Current >= MinMessagesPerAccount),
            bySize,
            lapsed);
    }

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

        var accounts = new List<AccountUsageDto>();
        await using (var accountCmd = new NpgsqlCommand(@"
            SELECT a.id, a.name,
                   COUNT(DISTINCT e.message_id) FILTER (WHERE e.action = ANY(@actions)),
                   COUNT(DISTINCT e.manager_id) FILTER (WHERE e.action = ANY(@actions)),
                   (SELECT COUNT(*) FROM public.hd_managers mg WHERE mg.account_id = a.id)
            FROM public.hd_accounts a
            LEFT JOIN public.hd_events e ON e.account_id = a.id
            GROUP BY a.id, a.name
            ORDER BY 3 DESC, a.name", conn))
        {
            accountCmd.Parameters.AddWithValue("actions", activeActions);
            await using var reader = await accountCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var messages = (int)reader.GetInt64(2);
                accounts.Add(new AccountUsageDto(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    messages,
                    (int)reader.GetInt64(3),
                    (int)reader.GetInt64(4),
                    messages >= MinMessagesPerAccount));
            }
        }

        // Closed messages that had a template or an edit, split by whether the text was edited, and how many were sent.
        var editedRate = new EditRateDto(0, 0);
        var uneditedRate = new EditRateDto(0, 0);
        await using (var editCmd = new NpgsqlCommand(@"
            WITH closed AS (
                SELECT message_id,
                       bool_or(action = 'edited') AS edited,
                       bool_or(action = 'sent') AS sent
                FROM public.hd_events
                WHERE message_id IS NOT NULL
                GROUP BY message_id
                HAVING bool_or(action IN ('picked_template', 'edited'))
                   AND bool_or(action IN ('sent', 'left_without_sending'))
            )
            SELECT edited, COUNT(*), COUNT(*) FILTER (WHERE sent)
            FROM closed
            GROUP BY edited", conn))
        {
            await using var reader = await editCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var rate = new EditRateDto((int)reader.GetInt64(1), (int)reader.GetInt64(2));
                if (reader.GetBoolean(0)) editedRate = rate;
                else uneditedRate = rate;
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
            managers,
            MinMessagesPerAccount,
            accounts.Count(a => a.Counts),
            accounts,
            editedRate,
            uneditedRate);
    }
}
