using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RowadUmrahSystem.Web.Data;
using RowadUmrahSystem.Web.Models;
using RowadUmrahSystem.Web.Models.Mandoub;
using RowadUmrahSystem.Web.Services.Mandoub;
using RowadUmrahSystem.Web.Services;
using RowadUmrahSystem.Web.ViewModels.Api;

namespace RowadUmrahSystem.Web.Controllers.Api;

/// <summary>
/// Endpoints réservés à l'admin pour gérer les mandoubin et leurs retraits.
/// Route de base : /api/admin/mandoubin
/// </summary>
[ApiController]
[Route("api/admin/mandoubin")]
[Authorize]
public class MandoubAdminApiController : ControllerBase
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly MandoubService _mandoubService;
    private readonly IAuthEmailSender _emailSender;

    public MandoubAdminApiController(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        MandoubService mandoubService,
        IAuthEmailSender emailSender)
    {
        _context = context;
        _userManager = userManager;
        _mandoubService = mandoubService;
        _emailSender = emailSender;
    }

    // ── Vérification admin ───────────────────────────────────────────────────────

    private async Task<ApplicationUser?> GetAdminOrNullAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null || !user.IsActive) return null;

        // Main admin ou utilisateur avec permission ManageUsers
        if (MandoubService.IsAdmin(user)) return user;

        var permissions = await _context.UserPermissions
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == user.Id);
        return permissions?.CanManageUsers == true ? user : null;
    }

    // ── GET /api/admin/mandoubin/stats — tableau de bord statistiques ───────────

    [HttpGet("stats")]
    public async Task<IActionResult> Stats()
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var totalMandoubin   = await _context.MandoubProfiles.CountAsync();
        var activeMandoubin  = await _context.MandoubProfiles.CountAsync(m => m.Status == MandoubStatus.Active);
        var totalMoetamers   = await _context.MandoubMoetamers.CountAsync();

        var totalBalanceKwd  = totalMandoubin > 0
            ? await _context.MandoubProfiles.SumAsync(m => m.BalanceKwd)
            : 0m;

        var totalDistributedKwd = await _context.MandoubTransactions
            .Where(t => t.Amount > 0 && t.Type != MandoubTransactionType.AdminAdjustment)
            .SumAsync(t => (decimal?)t.Amount) ?? 0m;

        var pendingWd = await _context.WithdrawalRequests
            .Where(w => w.Status == WithdrawalStatus.Pending)
            .Select(w => w.AmountKwd)
            .ToListAsync();

        var approvedWdKwd = await _context.WithdrawalRequests
            .Where(w => w.Status == WithdrawalStatus.Approved)
            .SumAsync(w => (decimal?)w.AmountKwd) ?? 0m;

        var rejectedWdCount = await _context.WithdrawalRequests
            .CountAsync(w => w.Status == WithdrawalStatus.Rejected);

        // Top 5 mandoubin par solde
        var moetamerCounts = await _context.MandoubMoetamers
            .GroupBy(m => m.MandoubProfileId)
            .Select(g => new { ProfileId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.ProfileId, g => g.Count);

        var topProfiles = await _context.MandoubProfiles.AsNoTracking()
            .OrderByDescending(m => m.BalanceKwd)
            .Take(5)
            .ToListAsync();

        var topUserIds = topProfiles.Select(p => p.UserId).ToList();
        var topUsers = await _context.Users.AsNoTracking()
            .Where(u => topUserIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        var topMandoubin = topProfiles.Select(p =>
        {
            topUsers.TryGetValue(p.UserId, out var u);
            moetamerCounts.TryGetValue(p.Id, out var cnt);
            return new
            {
                id           = p.Id,
                fullName     = u?.FullName ?? string.Empty,
                referralCode = p.ReferralCode,
                balanceKwd   = p.BalanceKwd,
                moetamerCount = cnt,
                status       = p.Status.ToString()
            };
        }).ToList();

        return Ok(new
        {
            totalMandoubin,
            activeMandoubin,
            suspendedMandoubin       = totalMandoubin - activeMandoubin,
            totalMoetamers,
            totalBalanceKwd,
            totalDistributedKwd,
            pendingWithdrawalsCount  = pendingWd.Count,
            pendingWithdrawalsKwd    = pendingWd.Sum(),
            approvedWithdrawalsKwd   = approvedWdKwd,
            rejectedWithdrawalsCount = rejectedWdCount,
            topMandoubin
        });
    }

    // ── GET /api/admin/mandoubin — liste de tous les mandoubin ──────────────────

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] string? status = null)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        const int pageSize = 20;
        var skip = (Math.Max(1, page) - 1) * pageSize;

        var query = _context.MandoubProfiles.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<MandoubStatus>(status, true, out var s))
            query = query.Where(m => m.Status == s);

        var profiles = await query
            .OrderByDescending(m => m.CreatedAt)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync();

        var userIds = profiles.Select(p => p.UserId).ToList();
        var users = await _context.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        var moetamerCounts = await _context.MandoubMoetamers.AsNoTracking()
            .Where(m => profiles.Select(p => p.Id).Contains(m.MandoubProfileId))
            .GroupBy(m => m.MandoubProfileId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);

        var items = profiles.Select(p =>
        {
            users.TryGetValue(p.UserId, out var u);
            moetamerCounts.TryGetValue(p.Id, out var count);
            return new MandoubListItemDto(
                p.Id, p.UserId,
                u?.FullName ?? string.Empty,
                u?.Email,
                u?.PhoneNumber,
                p.Status.ToString(),
                p.BalanceKwd,
                count,
                p.ReferralCode,
                p.CreatedAt);
        }).ToList();

        var total = await _context.MandoubProfiles.CountAsync();
        return Ok(new { items, total, page, pageSize });
    }

    // ── POST /api/admin/mandoubin — créer un mandoub ─────────────────────────────

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateMandoubRequest request)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var (success, error, profile, tempPassword) = await _mandoubService.CreateMandoubAsync(
            admin.Id, request.FullName, request.Email, request.Phone, request.Notes);

        if (!success) return BadRequest(new { error });

        return Ok(new
        {
            profile!.Id,
            profile.ReferralCode,
            tempPassword,
            message = "تم إنشاء حساب المندوب بنجاح."
        });
    }

    // ── GET /api/admin/mandoubin/{id} — détail d'un mandoub ─────────────────────

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var profile = await _context.MandoubProfiles.FindAsync(id);
        if (profile == null) return NotFound();

        var user = await _userManager.FindByIdAsync(profile.UserId);

        var transactions = await _context.MandoubTransactions.AsNoTracking()
            .Where(t => t.MandoubProfileId == id)
            .OrderByDescending(t => t.CreatedAt)
            .Take(20)
            .Select(t => new MandoubTransactionDto(t.Id, t.Amount, t.BalanceAfter,
                t.Type.ToString(), t.Description, t.CreatedAt))
            .ToListAsync();

        var moetamerLinks = await _context.MandoubMoetamers.AsNoTracking()
            .Where(m => m.MandoubProfileId == id)
            .OrderByDescending(m => m.AddedAt)
            .ToListAsync();

        var moetamerUserIds = moetamerLinks.Select(m => m.UserId).ToList();
        var moetamerUsers = await _context.Users.AsNoTracking()
            .Where(u => moetamerUserIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        var moetamers = moetamerLinks.Select(m =>
        {
            moetamerUsers.TryGetValue(m.UserId, out var mu);
            return new MandoubMoetamerDto(m.UserId, mu?.FullName ?? string.Empty, mu?.PhoneNumber, m.AddedAt);
        }).ToList();

        var pendingWithdrawals = await _context.WithdrawalRequests.AsNoTracking()
            .Where(w => w.MandoubProfileId == id && w.Status == WithdrawalStatus.Pending)
            .Select(w => new WithdrawalListItemDto(
                w.Id, w.MandoubProfileId, user!.FullName,
                w.AmountKwd, w.Method.ToString(), w.PaymentDetails,
                w.Status.ToString(), w.AdminNote, w.RequestedAt, w.ProcessedAt))
            .ToListAsync();

        var dto = new MandoubDetailDto(
            profile.Id, profile.UserId,
            user?.FullName ?? string.Empty,
            user?.Email, user?.PhoneNumber,
            profile.Status.ToString(),
            profile.BalanceKwd,
            profile.ReferralCode,
            profile.Notes,
            profile.CreatedAt,
            transactions, moetamers, pendingWithdrawals);

        return Ok(dto);
    }

    // ── PUT /api/admin/mandoubin/{id}/suspend ─────────────────────────────────────

    [HttpPut("{id:int}/suspend")]
    public async Task<IActionResult> Suspend(int id)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var (success, error) = await _mandoubService.SuspendAsync(id);
        return success ? Ok(new { message = "تم إيقاف حساب المندوب." }) : BadRequest(new { error });
    }

    // ── PUT /api/admin/mandoubin/{id}/activate ────────────────────────────────────

    [HttpPut("{id:int}/activate")]
    public async Task<IActionResult> Activate(int id)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var (success, error) = await _mandoubService.ActivateAsync(id);
        return success ? Ok(new { message = "تم تفعيل حساب المندوب." }) : BadRequest(new { error });
    }

    // ── POST /api/admin/mandoubin/{id}/adjust-balance ─────────────────────────────

    [HttpPost("{id:int}/adjust-balance")]
    public async Task<IActionResult> AdjustBalance(int id, [FromBody] AdjustBalanceRequest request)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var (success, error) = await _mandoubService.AdjustBalanceAsync(id, request.Amount, request.Reason, admin.Id);
        if (!success) return BadRequest(new { error });

        var profile = await _context.MandoubProfiles.FindAsync(id);
        return Ok(new { balance = profile?.BalanceKwd, message = "تم تعديل الرصيد." });
    }

    // ── GET /api/admin/mandoubin/withdrawals — tous les retraits ─────────────────

    [HttpGet("withdrawals")]
    public async Task<IActionResult> Withdrawals([FromQuery] string? status = null, [FromQuery] int page = 1)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        const int pageSize = 20;
        var skip = (Math.Max(1, page) - 1) * pageSize;

        var query = _context.WithdrawalRequests.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<WithdrawalStatus>(status, true, out var s))
            query = query.Where(w => w.Status == s);
        else
            query = query.Where(w => w.Status == WithdrawalStatus.Pending);

        var withdrawals = await query
            .OrderByDescending(w => w.RequestedAt)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync();

        var profileIds = withdrawals.Select(w => w.MandoubProfileId).Distinct().ToList();
        var profiles = await _context.MandoubProfiles.AsNoTracking()
            .Where(p => profileIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id);

        var userIds = profiles.Values.Select(p => p.UserId).ToList();
        var users = await _context.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        var items = withdrawals.Select(w =>
        {
            profiles.TryGetValue(w.MandoubProfileId, out var p);
            var name = p != null && users.TryGetValue(p.UserId, out var u) ? u.FullName : string.Empty;
            return new WithdrawalListItemDto(
                w.Id, w.MandoubProfileId, name,
                w.AmountKwd, w.Method.ToString(), w.PaymentDetails,
                w.Status.ToString(), w.AdminNote, w.RequestedAt, w.ProcessedAt);
        }).ToList();

        var total = await query.CountAsync();
        return Ok(new { items, total, page, pageSize });
    }

    // ── POST /api/admin/mandoubin/withdrawals/{id}/approve ────────────────────────

    [HttpPost("withdrawals/{id:int}/approve")]
    public async Task<IActionResult> ApproveWithdrawal(int id)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var (success, error) = await _mandoubService.ApproveWithdrawalAsync(id, admin.Id);
        return success ? Ok(new { message = "تمت الموافقة على طلب السحب." }) : BadRequest(new { error });
    }

    // ── POST /api/admin/mandoubin/{id}/send-credentials ─────────────────────────

    [HttpPost("{id:int}/send-credentials")]
    public async Task<IActionResult> SendCredentials(int id, [FromBody] SendCredentialsRequest request)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var profile = await _context.MandoubProfiles.FindAsync(id);
        if (profile == null) return NotFound();

        var html = $"""
            <div style="font-family:Arial,sans-serif;direction:rtl;text-align:right;color:#111;max-width:520px;margin:0 auto">
              <div style="background:#7c4b1e;padding:24px 32px;border-radius:12px 12px 0 0;text-align:center">
                <h1 style="color:#f0d47a;margin:0;font-size:22px">رواد العمرة</h1>
                <p style="color:#e8c97a;margin:6px 0 0;font-size:14px">نظام إدارة المندوبين</p>
              </div>
              <div style="background:#fdfcf9;border:1px solid #e5d9c7;border-top:none;padding:28px 32px;border-radius:0 0 12px 12px">
                <h2 style="color:#4c3319;margin:0 0 8px">مرحباً بك في فريق رواد العمرة</h2>
                <p style="color:#666;margin:0 0 24px">تم إنشاء حسابك كمندوب. يمكنك تسجيل الدخول باستخدام البيانات التالية:</p>
                <div style="background:#f0fdf4;border:1px solid #bbf7d0;border-radius:10px;padding:16px 20px;margin-bottom:20px">
                  <div style="margin-bottom:12px">
                    <div style="font-size:11px;color:#666;font-weight:700;margin-bottom:3px">البريد الإلكتروني</div>
                    <code style="font-size:14px;color:#1a1a1a;direction:ltr;display:inline-block">{request.Email}</code>
                  </div>
                  <div style="margin-bottom:12px">
                    <div style="font-size:11px;color:#666;font-weight:700;margin-bottom:3px">رمز الإحالة الخاص بك</div>
                    <code style="font-size:22px;font-weight:900;color:#4c3319;letter-spacing:4px;background:#fff;padding:4px 12px;border-radius:7px;border:1px solid #e5d9c7">{profile.ReferralCode}</code>
                  </div>
                  <div>
                    <div style="font-size:11px;color:#666;font-weight:700;margin-bottom:3px">كلمة المرور المؤقتة</div>
                    <code style="font-size:14px;font-weight:700;color:#7c4b1e;background:#fff;padding:4px 12px;border-radius:7px;border:1px solid #e5d9c7;direction:ltr;display:inline-block">{request.TempPassword}</code>
                  </div>
                </div>
                <p style="color:#888;font-size:12px;margin:0">يُرجى تغيير كلمة المرور فور تسجيل دخولك الأول.</p>
              </div>
            </div>
            """;

        await _emailSender.SendHtmlAsync(request.Email, "بيانات حساب المندوب - رواد العمرة", html);
        return Ok(new { message = "تم إرسال بيانات الحساب بنجاح." });
    }

    // ── POST /api/admin/mandoubin/withdrawals/{id}/reject ─────────────────────────

    [HttpPost("withdrawals/{id:int}/reject")]
    public async Task<IActionResult> RejectWithdrawal(int id, [FromBody] RejectWithdrawalRequest request)
    {
        var admin = await GetAdminOrNullAsync();
        if (admin == null) return Forbid();

        var (success, error) = await _mandoubService.RejectWithdrawalAsync(id, admin.Id, request.AdminNote);
        return success ? Ok(new { message = "تم رفض طلب السحب." }) : BadRequest(new { error });
    }
}
