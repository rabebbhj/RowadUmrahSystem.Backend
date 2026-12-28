using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RowadUmrahSystem.Web.Data;
using RowadUmrahSystem.Web.Models;
using RowadUmrahSystem.Web.Models.Mandoub;
using RowadUmrahSystem.Web.Services.Rewards;

namespace RowadUmrahSystem.Web.Services.Mandoub;

/// <summary>
/// Logique métier du système mandoub : création, gains KD, mo3tamirin, retraits.
/// CE SERVICE NE TOUCHE PAS À L'AFFICHAGE. Toute règle de calcul et tout débit/crédit
/// passe par ici, pour qu'ils restent testables et cohérents.
/// </summary>
public class MandoubService
{
    private const string MainAdminEmail = "admin@rowad.local";
    private const string MandoubCodePrefix = "MND-";
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int CodeLength = 4;

    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly MandoubConfig _config = new();
    private readonly RewardConfig _rewardConfig = new();

    public MandoubService(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
    {
        _context = context;
        _userManager = userManager;
    }

    // ── Vérification admin ───────────────────────────────────────────────────────

    public static bool IsAdmin(ApplicationUser user) =>
        string.Equals(user.Email, MainAdminEmail, StringComparison.OrdinalIgnoreCase);

    // ── Création mandoub par l'admin ─────────────────────────────────────────────

    public async Task<(bool Success, string Error, MandoubProfile? Profile, string TempPassword)> CreateMandoubAsync(
        string adminUserId,
        string fullName,
        string email,
        string phone,
        string? notes)
    {
        email = email.Trim().ToLowerInvariant();
        fullName = fullName.Trim();
        phone = phone.Trim();

        if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(phone))
            return (false, "الاسم والبريد والهاتف مطلوبون.", null, string.Empty);

        if (await _userManager.FindByEmailAsync(email) != null)
            return (false, "يوجد حساب بهذا البريد الإلكتروني بالفعل.", null, string.Empty);

        // Create Identity user
        var tempPassword = GenerateTempPassword();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = fullName,
            PhoneNumber = phone,
            EmailConfirmed = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        var result = await _userManager.CreateAsync(user, tempPassword);
        if (!result.Succeeded)
            return (false, string.Join(" ", result.Errors.Select(e => e.Description)), null, string.Empty);

        await _userManager.AddToRoleAsync(user, "Mandoub");

        // Create mandoub profile
        var profile = new MandoubProfile
        {
            UserId = user.Id,
            ReferralCode = await GenerateUniqueMandoubCodeAsync(),
            Status = MandoubStatus.Active,
            BalanceKwd = 0m,
            Notes = notes,
            CreatedByAdminId = adminUserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.MandoubProfiles.Add(profile);
        await _context.SaveChangesAsync();

        // Bonus inscription mandoub (commission balance)
        if (_config.RegistrationBonusKwd > 0)
            await CreditAsync(profile, _config.RegistrationBonusKwd, MandoubTransactionType.RegistrationBonus,
                "مكافأة فتح حساب المندوب");

        return (true, string.Empty, profile, tempPassword);
    }

    // ── Mandoub ajoute un mo3tamer ───────────────────────────────────────────────

    public async Task<(bool Success, string Error, string UserId, string TempPassword)> AddMoetamerAsync(
        int mandoubProfileId,
        string fullName,
        string phone,
        string? email,
        string? civilId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null || profile.Status != MandoubStatus.Active)
            return (false, "حساب المندوب غير موجود أو موقوف.", string.Empty, string.Empty);

        fullName = fullName.Trim();
        phone = phone.Trim();

        // If no email, generate an internal one (non-routable)
        var userEmail = string.IsNullOrWhiteSpace(email)
            ? $"moetamer_{Guid.NewGuid():N}@rowad.internal"
            : email.Trim().ToLowerInvariant();

        if (!userEmail.EndsWith("@rowad.internal") &&
            await _userManager.FindByEmailAsync(userEmail) != null)
            return (false, "يوجد حساب بهذا البريد الإلكتروني بالفعل.", string.Empty, string.Empty);

        var tempPassword = GenerateTempPassword();
        var moetamer = new ApplicationUser
        {
            UserName = userEmail,
            Email = userEmail,
            FullName = fullName,
            PhoneNumber = phone,
            EmailConfirmed = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        var result = await _userManager.CreateAsync(moetamer, tempPassword);
        if (!result.Succeeded)
            return (false, string.Join(" ", result.Errors.Select(e => e.Description)), string.Empty, string.Empty);

        await _userManager.AddToRoleAsync(moetamer, "Traveler");

        // Link mo3tamer → mandoub
        _context.MandoubMoetamers.Add(new MandoubMoetamer
        {
            MandoubProfileId = mandoubProfileId,
            UserId = moetamer.Id,
            AddedAt = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();

        // Credit mandoub
        if (_config.MoetamerAddedBonusKwd > 0)
            await CreditAsync(profile, _config.MoetamerAddedBonusKwd, MandoubTransactionType.MoetamerAdded,
                $"إضافة معتمر: {fullName}", relatedUserId: moetamer.Id);

        return (true, string.Empty, moetamer.Id, tempPassword);
    }

    // ── Réservation payée d'un mo3tamer du mandoub ────────────────────────────────

    /// <summary>Appelé quand la passerelle a confirmé le paiement. Une seule fois par réservation.</summary>
    public async Task CreditBookingCommissionAsync(string travelerUserId, string bookingReference)
    {
        if (_config.BookingCommissionKwd <= 0) return;
        var link = await _context.MandoubMoetamers.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == travelerUserId);
        if (link == null) return;
        var profile = await _context.MandoubProfiles.FindAsync(link.MandoubProfileId);
        if (profile == null || profile.Status != MandoubStatus.Active) return;

        var description = $"عمولة حجز {bookingReference}";
        if (await _context.MandoubTransactions.AnyAsync(t => t.MandoubProfileId == profile.Id
                && t.Type == MandoubTransactionType.BookingCommission && t.Description == description)) return;

        await CreditAsync(profile, _config.BookingCommissionKwd, MandoubTransactionType.BookingCommission, description, relatedUserId: travelerUserId);
    }

    // ── User s'inscrit via QR/lien mandoub ──────────────────────────────────────

    public async Task<(bool Success, string Error)> HandleMandoubReferralAsync(
        string mandoubCode,
        string newUserId)
    {
        mandoubCode = (mandoubCode ?? string.Empty).Trim().ToUpperInvariant();
        var profile = await _context.MandoubProfiles
            .FirstOrDefaultAsync(m => m.ReferralCode == mandoubCode && m.Status == MandoubStatus.Active);
        if (profile == null)
            return (false, "كود المندوب غير صحيح أو غير نشط.");

        // Load or create reward account for the user
        var account = await _context.RewardAccounts.FirstOrDefaultAsync(r => r.UserId == newUserId);
        if (account != null && account.ReferredByMandoubId != null)
            return (false, "تم استخدام كود مندوب مسبقاً.");

        if (account == null)
        {
            account = new RewardAccount
            {
                UserId = newUserId,
                ReferralCode = await GenerateUniqueUserCodeAsync(),
                ReferredByMandoubId = profile.Id,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _context.RewardAccounts.Add(account);
        }
        else
        {
            account.ReferredByMandoubId = profile.Id;
            account.UpdatedAt = DateTime.UtcNow;
        }

        // Bonus points for the new user (more than the standard welcome)
        var bonusPoints = _config.MandoubReferralWelcomePoints;
        if (bonusPoints > 0)
        {
            account.PointsBalance += bonusPoints;
            _context.PointsTransactions.Add(new PointsTransaction
            {
                UserId = newUserId,
                Amount = bonusPoints,
                BalanceAfter = account.PointsBalance,
                Type = "mandoub_referral",
                Description = "نقاط ترحيب - تسجيل عبر رمز المندوب",
                ExpiresAt = DateTime.UtcNow.AddMonths(_rewardConfig.PointsExpiryMonths),
                Status = PointsStatuses.Confirmed
            });
        }

        await _context.SaveChangesAsync();

        // Credit mandoub (3 KD)
        if (_config.UserReferralBonusKwd > 0)
            await CreditAsync(profile, _config.UserReferralBonusKwd, MandoubTransactionType.UserReferral,
                "تسجيل مستخدم جديد عبر رمزك", relatedUserId: newUserId);

        return (true, string.Empty);
    }

    // ── Retrait : mandoub soumet, admin approuve/refuse ──────────────────────────

    public async Task<(bool Success, string Error)> SubmitWithdrawalAsync(
        int mandoubProfileId,
        decimal amountKwd,
        WithdrawalMethod method,
        string? paymentDetails)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null || profile.Status != MandoubStatus.Active)
            return (false, "حساب المندوب غير موجود أو موقوف.");

        if (amountKwd < _config.MinWithdrawalKwd)
            return (false, $"الحد الأدنى للسحب هو {_config.MinWithdrawalKwd} د.ك.");

        if (profile.BalanceKwd < amountKwd)
            return (false, "الرصيد غير كافٍ.");

        var hasPending = await _context.WithdrawalRequests
            .AnyAsync(w => w.MandoubProfileId == mandoubProfileId && w.Status == WithdrawalStatus.Pending);
        if (hasPending)
            return (false, "يوجد طلب سحب قيد المراجعة بالفعل.");

        _context.WithdrawalRequests.Add(new WithdrawalRequest
        {
            MandoubProfileId = mandoubProfileId,
            AmountKwd = amountKwd,
            Method = method,
            PaymentDetails = paymentDetails,
            Status = WithdrawalStatus.Pending,
            RequestedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync();
        return (true, string.Empty);
    }

    public async Task<(bool Success, string Error)> ApproveWithdrawalAsync(int withdrawalId, string adminUserId)
    {
        var withdrawal = await _context.WithdrawalRequests.FindAsync(withdrawalId);
        if (withdrawal == null || withdrawal.Status != WithdrawalStatus.Pending)
            return (false, "الطلب غير موجود أو لم يعد في انتظار المراجعة.");

        var profile = await _context.MandoubProfiles.FindAsync(withdrawal.MandoubProfileId);
        if (profile == null)
            return (false, "حساب المندوب غير موجود.");

        if (profile.BalanceKwd < withdrawal.AmountKwd)
            return (false, "رصيد المندوب غير كافٍ لإتمام السحب.");

        withdrawal.Status = WithdrawalStatus.Approved;
        withdrawal.ProcessedByAdminId = adminUserId;
        withdrawal.ProcessedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        await DebitAsync(profile, withdrawal.AmountKwd, MandoubTransactionType.WithdrawalDebit,
            $"سحب {withdrawal.AmountKwd} د.ك - معتمد من الإدارة");

        return (true, string.Empty);
    }

    public async Task<(bool Success, string Error)> RejectWithdrawalAsync(int withdrawalId, string adminUserId, string adminNote)
    {
        var withdrawal = await _context.WithdrawalRequests.FindAsync(withdrawalId);
        if (withdrawal == null || withdrawal.Status != WithdrawalStatus.Pending)
            return (false, "الطلب غير موجود أو لم يعد في انتظار المراجعة.");

        withdrawal.Status = WithdrawalStatus.Rejected;
        withdrawal.ProcessedByAdminId = adminUserId;
        withdrawal.ProcessedAt = DateTime.UtcNow;
        withdrawal.AdminNote = adminNote?.Trim();
        await _context.SaveChangesAsync();

        return (true, string.Empty);
    }

    // ── Suspension / activation ───────────────────────────────────────────────────

    public async Task<(bool Success, string Error)> SuspendAsync(int mandoubProfileId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null) return (false, "المندوب غير موجود.");
        profile.Status = MandoubStatus.Suspended;
        profile.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return (true, string.Empty);
    }

    public async Task<(bool Success, string Error)> ActivateAsync(int mandoubProfileId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null) return (false, "المندوب غير موجود.");
        profile.Status = MandoubStatus.Active;
        profile.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return (true, string.Empty);
    }

    // ── Ajustement manuel par l'admin ─────────────────────────────────────────────

    public async Task<(bool Success, string Error)> AdjustBalanceAsync(
        int mandoubProfileId,
        decimal amount,
        string reason,
        string adminUserId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null) return (false, "المندوب غير موجود.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "السبب مطلوب.");

        if (amount > 0)
            await CreditAsync(profile, amount, MandoubTransactionType.AdminAdjustment, $"تعديل إداري: {reason.Trim()}");
        else if (amount < 0)
        {
            if (profile.BalanceKwd + amount < 0)
                return (false, "الرصيد غير كافٍ لهذا الخصم.");
            await DebitAsync(profile, Math.Abs(amount), MandoubTransactionType.AdminAdjustment, $"تعديل إداري: {reason.Trim()}");
        }

        return (true, string.Empty);
    }

    // ── Helpers internes ─────────────────────────────────────────────────────────

    private async Task CreditAsync(MandoubProfile profile, decimal amount,
        MandoubTransactionType type, string description, string? relatedUserId = null)
    {
        profile.BalanceKwd += amount;
        profile.UpdatedAt = DateTime.UtcNow;
        await MirrorToWalletAsync(profile.UserId, amount, type, description);

        _context.MandoubTransactions.Add(new MandoubTransaction
        {
            MandoubProfileId = profile.Id,
            Amount = amount,
            BalanceAfter = profile.BalanceKwd,
            Type = type,
            Description = description,
            RelatedUserId = relatedUserId,
            CreatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync();
    }

    /// <summary>The mandoub balance and the wallet shown in the mobile app are the same money: every change is applied to both.</summary>
    private async Task MirrorToWalletAsync(string userId, decimal amount, MandoubTransactionType kind, string description)
    {
        var account = await _context.RewardAccounts.FirstOrDefaultAsync(r => r.UserId == userId);
        if (account == null)
        {
            account = new RewardAccount
            {
                UserId = userId,
                ReferralCode = await GenerateUniqueUserCodeAsync(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _context.RewardAccounts.Add(account);
        }
        account.WalletBalance += amount;
        account.UpdatedAt = DateTime.UtcNow;
        _context.WalletTransactions.Add(new WalletTransaction
        {
            UserId = userId,
            Amount = amount,
            BalanceAfter = account.WalletBalance,
            Type = $"mandoub_{kind}",
            Description = description,
        });
    }

    private async Task DebitAsync(MandoubProfile profile, decimal amount,
        MandoubTransactionType type, string description)
    {
        profile.BalanceKwd -= amount;
        profile.UpdatedAt = DateTime.UtcNow;
        await MirrorToWalletAsync(profile.UserId, -amount, type, description);

        _context.MandoubTransactions.Add(new MandoubTransaction
        {
            MandoubProfileId = profile.Id,
            Amount = -amount,
            BalanceAfter = profile.BalanceKwd,
            Type = type,
            Description = description,
            CreatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync();
    }

    private static string GenerateTempPassword()
    {
        var bytes = RandomNumberGenerator.GetBytes(12);
        var digit = RandomNumberGenerator.GetInt32(0, 10).ToString();
        var base64Part = Convert.ToBase64String(bytes)[..7];
        return "Rwd@" + digit + base64Part;
    }

    private async Task<string> GenerateUniqueMandoubCodeAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            var chars = new char[CodeLength];
            for (var j = 0; j < CodeLength; j++)
                chars[j] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
            var code = MandoubCodePrefix + new string(chars);
            if (!await _context.MandoubProfiles.AnyAsync(m => m.ReferralCode == code))
                return code;
        }
        throw new InvalidOperationException("Impossible de générer un code unique pour le mandoub.");
    }

    private async Task<string> GenerateUniqueUserCodeAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            var code = RewardMath.MakeCode(max => RandomNumberGenerator.GetInt32(max));
            if (!await _context.RewardAccounts.AnyAsync(r => r.ReferralCode == code))
                return code;
        }
        throw new InvalidOperationException("Impossible de générer un code unique pour l'utilisateur.");
    }
}


