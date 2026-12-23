using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RowadUmrahSystem.Web.Data;
using RowadUmrahSystem.Web.Models;
using RowadUmrahSystem.Web.Models.Mandoub;
using RowadUmrahSystem.Web.Services.Rewards;

namespace RowadUmrahSystem.Web.Services.Mandoub;

/// <summary>
/// Logique mÃ©tier du systÃ¨me mandoub : crÃ©ation, gains KD, mo3tamirin, retraits.
/// CE SERVICE NE TOUCHE PAS Ã€ L'AFFICHAGE. Toute rÃ¨gle de calcul et tout dÃ©bit/crÃ©dit
/// passe par ici, pour qu'ils restent testables et cohÃ©rents.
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

    // â”€â”€ VÃ©rification admin â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public static bool IsAdmin(ApplicationUser user) =>
        string.Equals(user.Email, MainAdminEmail, StringComparison.OrdinalIgnoreCase);

    // â”€â”€ CrÃ©ation mandoub par l'admin â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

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
            return (false, "Ø§Ù„Ø§Ø³Ù… ÙˆØ§Ù„Ø¨Ø±ÙŠØ¯ ÙˆØ§Ù„Ù‡Ø§ØªÙ Ù…Ø·Ù„ÙˆØ¨ÙˆÙ†.", null, string.Empty);

        if (await _userManager.FindByEmailAsync(email) != null)
            return (false, "ÙŠÙˆØ¬Ø¯ Ø­Ø³Ø§Ø¨ Ø¨Ù‡Ø°Ø§ Ø§Ù„Ø¨Ø±ÙŠØ¯ Ø§Ù„Ø¥Ù„ÙƒØªØ±ÙˆÙ†ÙŠ Ø¨Ø§Ù„ÙØ¹Ù„.", null, string.Empty);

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

        // Also credit the user wallet (RewardAccount) with the same bonus
        if (_config.RegistrationBonusKwd > 0)
        {
            var rewardAccount = await _context.RewardAccounts.FirstOrDefaultAsync(r => r.UserId == user.Id);
            if (rewardAccount == null)
            {
                rewardAccount = new RewardAccount
                {
                    UserId = user.Id,
                    ReferralCode = await GenerateUniqueUserCodeAsync(),
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                _context.RewardAccounts.Add(rewardAccount);
            }
            rewardAccount.WalletBalance += _config.RegistrationBonusKwd;
            rewardAccount.UpdatedAt = DateTime.UtcNow;
            _context.WalletTransactions.Add(new WalletTransaction
            {
                UserId = user.Id,
                Amount = _config.RegistrationBonusKwd,
                BalanceAfter = rewardAccount.WalletBalance,
                Type = "mandoub_welcome",
                Description = "مكافأة فتح حساب المندوب",
            });
            await _context.SaveChangesAsync();
        }

        return (true, string.Empty, profile, tempPassword);
    }

    // â”€â”€ Mandoub ajoute un mo3tamer â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public async Task<(bool Success, string Error, string UserId, string TempPassword)> AddMoetamerAsync(
        int mandoubProfileId,
        string fullName,
        string phone,
        string? email,
        string? civilId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null || profile.Status != MandoubStatus.Active)
            return (false, "Ø­Ø³Ø§Ø¨ Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯ Ø£Ùˆ Ù…ÙˆÙ‚ÙˆÙ.", string.Empty, string.Empty);

        fullName = fullName.Trim();
        phone = phone.Trim();

        // If no email, generate an internal one (non-routable)
        var userEmail = string.IsNullOrWhiteSpace(email)
            ? $"moetamer_{Guid.NewGuid():N}@rowad.internal"
            : email.Trim().ToLowerInvariant();

        if (!userEmail.EndsWith("@rowad.internal") &&
            await _userManager.FindByEmailAsync(userEmail) != null)
            return (false, "ÙŠÙˆØ¬Ø¯ Ø­Ø³Ø§Ø¨ Ø¨Ù‡Ø°Ø§ Ø§Ù„Ø¨Ø±ÙŠØ¯ Ø§Ù„Ø¥Ù„ÙƒØªØ±ÙˆÙ†ÙŠ Ø¨Ø§Ù„ÙØ¹Ù„.", string.Empty, string.Empty);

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

        // Link mo3tamer â†’ mandoub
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
                $"Ø¥Ø¶Ø§ÙØ© Ù…Ø¹ØªÙ…Ø±: {fullName}", relatedUserId: moetamer.Id);

        return (true, string.Empty, moetamer.Id, tempPassword);
    }

    // â”€â”€ User s'inscrit via QR/lien mandoub â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public async Task<(bool Success, string Error)> HandleMandoubReferralAsync(
        string mandoubCode,
        string newUserId)
    {
        mandoubCode = (mandoubCode ?? string.Empty).Trim().ToUpperInvariant();
        var profile = await _context.MandoubProfiles
            .FirstOrDefaultAsync(m => m.ReferralCode == mandoubCode && m.Status == MandoubStatus.Active);
        if (profile == null)
            return (false, "ÙƒÙˆØ¯ Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± ØµØ­ÙŠØ­ Ø£Ùˆ ØºÙŠØ± Ù†Ø´Ø·.");

        // Load or create reward account for the user
        var account = await _context.RewardAccounts.FirstOrDefaultAsync(r => r.UserId == newUserId);
        if (account != null && account.ReferredByMandoubId != null)
            return (false, "ØªÙ… Ø§Ø³ØªØ®Ø¯Ø§Ù… ÙƒÙˆØ¯ Ù…Ù†Ø¯ÙˆØ¨ Ù…Ø³Ø¨Ù‚Ø§Ù‹.");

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
                Description = "Ù†Ù‚Ø§Ø· ØªØ±Ø­ÙŠØ¨ - ØªØ³Ø¬ÙŠÙ„ Ø¹Ø¨Ø± Ø±Ù…Ø² Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨",
                ExpiresAt = DateTime.UtcNow.AddMonths(_rewardConfig.PointsExpiryMonths),
                Status = PointsStatuses.Confirmed
            });
        }

        await _context.SaveChangesAsync();

        // Credit mandoub (3 KD)
        if (_config.UserReferralBonusKwd > 0)
            await CreditAsync(profile, _config.UserReferralBonusKwd, MandoubTransactionType.UserReferral,
                "ØªØ³Ø¬ÙŠÙ„ Ù…Ø³ØªØ®Ø¯Ù… Ø¬Ø¯ÙŠØ¯ Ø¹Ø¨Ø± Ø±Ù…Ø²Ùƒ", relatedUserId: newUserId);

        return (true, string.Empty);
    }

    // â”€â”€ Retrait : mandoub soumet, admin approuve/refuse â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public async Task<(bool Success, string Error)> SubmitWithdrawalAsync(
        int mandoubProfileId,
        decimal amountKwd,
        WithdrawalMethod method,
        string? paymentDetails)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null || profile.Status != MandoubStatus.Active)
            return (false, "Ø­Ø³Ø§Ø¨ Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯ Ø£Ùˆ Ù…ÙˆÙ‚ÙˆÙ.");

        if (amountKwd < _config.MinWithdrawalKwd)
            return (false, $"Ø§Ù„Ø­Ø¯ Ø§Ù„Ø£Ø¯Ù†Ù‰ Ù„Ù„Ø³Ø­Ø¨ Ù‡Ùˆ {_config.MinWithdrawalKwd} Ø¯.Ùƒ.");

        if (profile.BalanceKwd < amountKwd)
            return (false, "Ø§Ù„Ø±ØµÙŠØ¯ ØºÙŠØ± ÙƒØ§ÙÙ.");

        var hasPending = await _context.WithdrawalRequests
            .AnyAsync(w => w.MandoubProfileId == mandoubProfileId && w.Status == WithdrawalStatus.Pending);
        if (hasPending)
            return (false, "ÙŠÙˆØ¬Ø¯ Ø·Ù„Ø¨ Ø³Ø­Ø¨ Ù‚ÙŠØ¯ Ø§Ù„Ù…Ø±Ø§Ø¬Ø¹Ø© Ø¨Ø§Ù„ÙØ¹Ù„.");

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
            return (false, "Ø§Ù„Ø·Ù„Ø¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯ Ø£Ùˆ Ù„Ù… ÙŠØ¹Ø¯ ÙÙŠ Ø§Ù†ØªØ¸Ø§Ø± Ø§Ù„Ù…Ø±Ø§Ø¬Ø¹Ø©.");

        var profile = await _context.MandoubProfiles.FindAsync(withdrawal.MandoubProfileId);
        if (profile == null)
            return (false, "Ø­Ø³Ø§Ø¨ Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯.");

        if (profile.BalanceKwd < withdrawal.AmountKwd)
            return (false, "Ø±ØµÙŠØ¯ Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± ÙƒØ§ÙÙ Ù„Ø¥ØªÙ…Ø§Ù… Ø§Ù„Ø³Ø­Ø¨.");

        withdrawal.Status = WithdrawalStatus.Approved;
        withdrawal.ProcessedByAdminId = adminUserId;
        withdrawal.ProcessedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        await DebitAsync(profile, withdrawal.AmountKwd, MandoubTransactionType.WithdrawalDebit,
            $"Ø³Ø­Ø¨ {withdrawal.AmountKwd} Ø¯.Ùƒ - Ù…Ø¹ØªÙ…Ø¯ Ù…Ù† Ø§Ù„Ø¥Ø¯Ø§Ø±Ø©");

        return (true, string.Empty);
    }

    public async Task<(bool Success, string Error)> RejectWithdrawalAsync(int withdrawalId, string adminUserId, string adminNote)
    {
        var withdrawal = await _context.WithdrawalRequests.FindAsync(withdrawalId);
        if (withdrawal == null || withdrawal.Status != WithdrawalStatus.Pending)
            return (false, "Ø§Ù„Ø·Ù„Ø¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯ Ø£Ùˆ Ù„Ù… ÙŠØ¹Ø¯ ÙÙŠ Ø§Ù†ØªØ¸Ø§Ø± Ø§Ù„Ù…Ø±Ø§Ø¬Ø¹Ø©.");

        withdrawal.Status = WithdrawalStatus.Rejected;
        withdrawal.ProcessedByAdminId = adminUserId;
        withdrawal.ProcessedAt = DateTime.UtcNow;
        withdrawal.AdminNote = adminNote?.Trim();
        await _context.SaveChangesAsync();

        return (true, string.Empty);
    }

    // â”€â”€ Suspension / activation â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public async Task<(bool Success, string Error)> SuspendAsync(int mandoubProfileId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null) return (false, "Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯.");
        profile.Status = MandoubStatus.Suspended;
        profile.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return (true, string.Empty);
    }

    public async Task<(bool Success, string Error)> ActivateAsync(int mandoubProfileId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null) return (false, "Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯.");
        profile.Status = MandoubStatus.Active;
        profile.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return (true, string.Empty);
    }

    // â”€â”€ Ajustement manuel par l'admin â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public async Task<(bool Success, string Error)> AdjustBalanceAsync(
        int mandoubProfileId,
        decimal amount,
        string reason,
        string adminUserId)
    {
        var profile = await _context.MandoubProfiles.FindAsync(mandoubProfileId);
        if (profile == null) return (false, "Ø§Ù„Ù…Ù†Ø¯ÙˆØ¨ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯.");
        if (string.IsNullOrWhiteSpace(reason)) return (false, "Ø§Ù„Ø³Ø¨Ø¨ Ù…Ø·Ù„ÙˆØ¨.");

        if (amount > 0)
            await CreditAsync(profile, amount, MandoubTransactionType.AdminAdjustment, $"ØªØ¹Ø¯ÙŠÙ„ Ø¥Ø¯Ø§Ø±ÙŠ: {reason.Trim()}");
        else if (amount < 0)
        {
            if (profile.BalanceKwd + amount < 0)
                return (false, "Ø§Ù„Ø±ØµÙŠØ¯ ØºÙŠØ± ÙƒØ§ÙÙ Ù„Ù‡Ø°Ø§ Ø§Ù„Ø®ØµÙ….");
            await DebitAsync(profile, Math.Abs(amount), MandoubTransactionType.AdminAdjustment, $"ØªØ¹Ø¯ÙŠÙ„ Ø¥Ø¯Ø§Ø±ÙŠ: {reason.Trim()}");
        }

        return (true, string.Empty);
    }

    // â”€â”€ Helpers internes â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    private async Task CreditAsync(MandoubProfile profile, decimal amount,
        MandoubTransactionType type, string description, string? relatedUserId = null)
    {
        profile.BalanceKwd += amount;
        profile.UpdatedAt = DateTime.UtcNow;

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

    private async Task DebitAsync(MandoubProfile profile, decimal amount,
        MandoubTransactionType type, string description)
    {
        profile.BalanceKwd -= amount;
        profile.UpdatedAt = DateTime.UtcNow;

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
        throw new InvalidOperationException("Impossible de gÃ©nÃ©rer un code unique pour le mandoub.");
    }

    private async Task<string> GenerateUniqueUserCodeAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            var code = RewardMath.MakeCode(max => RandomNumberGenerator.GetInt32(max));
            if (!await _context.RewardAccounts.AnyAsync(r => r.ReferralCode == code))
                return code;
        }
        throw new InvalidOperationException("Impossible de gÃ©nÃ©rer un code unique pour l'utilisateur.");
    }
}


