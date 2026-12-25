using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Schale.Data;
using Schale_Server.Core.NetworkProtocol.Handlers;
using Schale_Server.Services;

namespace Schale_Server.Controllers;

// Single-player owner maintenance only. Protected by the same AdminAuth as
// the local wallet ledger. No endpoint here accepts game traffic.
[ApiController]
[Route("api/admin/local-account")]
[AdminAuth]
public class LocalAccountMaintenanceController : ControllerBase
{
    private readonly IDbContextFactory<SchaleDataContext> _dbFactory;
    private readonly AccountHandler _accounts;

    public LocalAccountMaintenanceController(
        IDbContextFactory<SchaleDataContext> dbFactory,
        AccountHandler accounts)
    {
        _dbFactory = dbFactory;
        _accounts = accounts;
    }

    [HttpPost("{serverId:long}/reset")]
    public async Task<IActionResult> ResetToFreshAccount(long serverId)
    {
        if (serverId != 2)
            return BadRequest(new { error = "This maintenance endpoint is pinned to the local owner account UID 2." });

        await using var db = await _dbFactory.CreateDbContextAsync();
        var account = await _accounts.ResetLocalAccount(db, serverId);
        return Ok(new
        {
            success = true,
            serverId = account.ServerId,
            nickname = account.Nickname,
            level = account.Level,
            exp = account.Exp,
            publisherAccountId = account.PublisherAccountId,
            next = "Reconnect the game client to register/name the fresh account.",
        });
    }
}
