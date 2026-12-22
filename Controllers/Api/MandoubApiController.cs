using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RowadUmrahSystem.Web.Data;
using RowadUmrahSystem.Web.Models;
using RowadUmrahSystem.Web.Models.Mandoub;
using RowadUmrahSystem.Web.Services.Mandoub;
using RowadUmrahSystem.Web.ViewModels.Api;

namespace RowadUmrahSystem.Web.Controllers.Api;

/// <summary>
/// Endpoints pour l'interface mobile du mandoub.
/// Route de base : /api/mandoub
/// Toutes les routes nécessitent un compte avec le rôle "Mandoub" et un profil actif.
/// </summary>
[ApiController]
[Route("api/mandoub")]
[Authorize]
public class MandoubApiController : ControllerBase
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly MandoubService _mandoubService;
    private readonly MandoubConfig _config = new();

    public MandoubApiController(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        MandoubService mandoubService)
    {
        _context = context;
        _userManager = userManager;
        _mandoubService = mandoubService;
    }

    // ── Helper : charge le profil actif du mandoub connecté ─────────────────────

    private async Task<(ApplicationUser? User, MandoubProfile? Profile)> GetActiveMandoubAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null || !user.IsActive) return (null, null);

        var profile = await _context.MandoubProfiles
            .FirstOrDefaultAsync(m => m.UserId == user.Id);

        // Profile must exist and be active
        if (profile == null || profile.Status != MandoubStatus.Active)
            return (user, null);

        return (user, profile);
    }

    // ── GET /api/mandoub/me — solde, stats, code QR ──────────────────────────────

    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var (user, profile) = await GetActiveMandoubAsync();
        if (user == null) return Unauthorized();
        if (profile == null) return Forbid();

        var moetamerCount = await _context.MandoubMoetamers
            .CountAsync(m => m.MandoubProfileId == profile.Id);

        return Ok(new MandoubMeDto(
            profile.Id,
            user.FullName,
            user.Email,
            user.PhoneNumber,
            profile.BalanceKwd,
            moetamerCount,
            profile.ReferralCode,
            profile.Status.ToString(),
            profile.BalanceKwd >= _config.MinWithdrawalKwd,
            _config.MinWithdrawalKwd));
    }

    // ── GET /api/mandoub/transactions?page=1 — historique des gains/débits ───────

    [HttpGet("transactions")]
    public async Task<IActionResult> Transactions([FromQuery] int page = 1)
    {
        var (user, profile) = await GetActiveMandoubAsync();
        if (user == null) return Unauthorized();
        if (profile == null) return Forbid();

        const int pageSize = 20;
        var skip = (Math.Max(1, page) - 1) * pageSize;

        var items = await _context.MandoubTransactions.AsNoTracking()
            .Where(t => t.MandoubProfileId == profile.Id)
            .OrderByDescending(t => t.CreatedAt)
            .Skip(skip)
            .Take(pageSize)
            .Select(t => new MandoubTransactionDto(
                t.Id, t.Amount, t.BalanceAfter,
                t.Type.ToString(), t.Description, t.CreatedAt))
            .ToListAsync();

        var total = await _context.MandoubTransactions.CountAsync(t => t.MandoubProfileId == profile.Id);
        return Ok(new { items, total, page, pageSize });
    }

    // ── GET /api/mandoub/moetamers?page=1 — liste des mo3tamirin ajoutés ─────────

    [HttpGet("moetamers")]
    public async Task<IActionResult> Moetamers([FromQuery] int page = 1)
    {
        var (user, profile) = await GetActiveMandoubAsync();
        if (user == null) return Unauthorized();
        if (profile == null) return Forbid();

        const int pageSize = 20;
        var skip = (Math.Max(1, page) - 1) * pageSize;

        var links = await _context.MandoubMoetamers.AsNoTracking()
            .Where(m => m.MandoubProfileId == profile.Id)
            .OrderByDescending(m => m.AddedAt)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync();

        var userIds = links.Select(l => l.UserId).ToList();
        var users = await _context.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        var items = links.Select(l =>
        {
            users.TryGetValue(l.UserId, out var mu);
            return new MandoubMoetamerDto(l.UserId, mu?.FullName ?? string.Empty, mu?.PhoneNumber, l.AddedAt);
        }).ToList();

        var total = await _context.MandoubMoetamers.CountAsync(m => m.MandoubProfileId == profile.Id);
        return Ok(new { items, total, page, pageSize });
    }

    // ── POST /api/mandoub/moetamers — ajouter un mo3tamer ────────────────────────

    [HttpPost("moetamers")]
    public async Task<IActionResult> AddMoetamer([FromBody] AddMoetamerRequest request)
    {
        var (user, profile) = await GetActiveMandoubAsync();
        if (user == null) return Unauthorized();
        if (profile == null) return Forbid();

        if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.Phone))
            return BadRequest(new { error = "الاسم والهاتف مطلوبان." });

        var (success, error, userId, tempPassword) = await _mandoubService.AddMoetamerAsync(
            profile.Id, request.FullName, request.Phone, request.Email, request.CivilId);

        if (!success) return BadRequest(new { error });

        return Ok(new
        {
            userId,
            tempPassword,
            newBalance = (await _context.MandoubProfiles.FindAsync(profile.Id))?.BalanceKwd,
            message = "تم إضافة المعتمر بنجاح."
        });
    }

    // ── POST /api/mandoub/withdrawals — soumettre une demande de retrait ──────────

    [HttpPost("withdrawals")]
    public async Task<IActionResult> SubmitWithdrawal([FromBody] SubmitWithdrawalRequest request)
    {
        var (user, profile) = await GetActiveMandoubAsync();
        if (user == null) return Unauthorized();
        if (profile == null) return Forbid();

        if (!Enum.TryParse<WithdrawalMethod>(request.Method, true, out var method))
            return BadRequest(new { error = "طريقة السحب غير صحيحة. الخيارات: BankTransfer, CashAtOffice" });

        var (success, error) = await _mandoubService.SubmitWithdrawalAsync(
            profile.Id, request.AmountKwd, method, request.PaymentDetails);

        return success
            ? Ok(new { message = "تم إرسال طلب السحب. ستتم مراجعته من قِبل الإدارة." })
            : BadRequest(new { error });
    }

    // ── GET /api/mandoub/withdrawals — historique des retraits du mandoub ─────────

    [HttpGet("withdrawals")]
    public async Task<IActionResult> Withdrawals([FromQuery] int page = 1)
    {
        var (user, profile) = await GetActiveMandoubAsync();
        if (user == null) return Unauthorized();
        if (profile == null) return Forbid();

        const int pageSize = 20;
        var skip = (Math.Max(1, page) - 1) * pageSize;

        var items = await _context.WithdrawalRequests.AsNoTracking()
            .Where(w => w.MandoubProfileId == profile.Id)
            .OrderByDescending(w => w.RequestedAt)
            .Skip(skip)
            .Take(pageSize)
            .Select(w => new
            {
                w.Id,
                w.AmountKwd,
                Method = w.Method.ToString(),
                w.PaymentDetails,
                Status = w.Status.ToString(),
                w.AdminNote,
                w.RequestedAt,
                w.ProcessedAt
            })
            .ToListAsync();

        var total = await _context.WithdrawalRequests.CountAsync(w => w.MandoubProfileId == profile.Id);
        return Ok(new { items, total, page, pageSize });
    }
}

/// <summary>
/// Endpoint public : user régulier applique un code mandoub après son inscription.
/// Route : /api/rewards/apply-mandoub-code
/// Ajouté ici pour garder la logique mandoub ensemble.
/// </summary>
[ApiController]
[Route("api/rewards")]
[Authorize]
public class MandoubReferralApiController : ControllerBase
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly MandoubService _mandoubService;

    public MandoubReferralApiController(
        UserManager<ApplicationUser> userManager,
        MandoubService mandoubService)
    {
        _userManager = userManager;
        _mandoubService = mandoubService;
    }

    /// <summary>
    /// POST /api/rewards/apply-mandoub-code
    /// User régulier saisit ou scanne le code QR d'un mandoub.
    /// Crédite 3 KD au mandoub et des points bonus au user.
    /// </summary>
    [HttpPost("apply-mandoub-code")]
    public async Task<IActionResult> ApplyMandoubCode([FromBody] ApplyMandoubCodeRequest request)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();

        if (string.IsNullOrWhiteSpace(request.Code))
            return BadRequest(new { error = "الكود مطلوب." });

        var (success, error) = await _mandoubService.HandleMandoubReferralAsync(request.Code, user.Id);
        return success
            ? Ok(new { message = "تم تطبيق كود المندوب. تم إضافة نقاط مكافأة لحسابك." })
            : BadRequest(new { error });
    }
}
