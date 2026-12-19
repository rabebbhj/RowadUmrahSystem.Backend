using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RowadUmrahSystem.Web.Data;
using RowadUmrahSystem.Web.Models;

namespace RowadUmrahSystem.Web.Controllers.Api
{
    [ApiController]
    [Authorize]
    [Route("api/my/documents")]
    public class MyDocumentsApiController : ControllerBase
    {
        private static readonly string[] AllowedTypes = ["PassportCopy", "CivilIdCopy", "PersonalPhoto"];
        private static readonly string[] AllowedExtensions = [".jpg", ".jpeg", ".png", ".pdf"];
        private const long MaxFileSize = 5 * 1024 * 1024;

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IWebHostEnvironment _environment;

        public MyDocumentsApiController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IWebHostEnvironment environment)
        {
            _context = context;
            _userManager = userManager;
            _environment = environment;
        }

        public sealed record DocumentDto(int Id, string DocumentType, string FileName, DateTime UploadedAt);

        /// <summary>GET /api/my/documents — list the current traveler's documents.</summary>
        [HttpGet]
        public async Task<ActionResult<IReadOnlyList<DocumentDto>>> GetMyDocuments()
        {
            var travelerId = await ResolveMyTravelerIdAsync();
            if (travelerId == null) return Ok(Array.Empty<DocumentDto>());

            var docs = await _context.TravelerDocuments
                .AsNoTracking()
                .Where(d => d.TravelerId == travelerId && !d.IsDeleted)
                .OrderByDescending(d => d.UploadedAt)
                .Select(d => new DocumentDto(d.Id, d.DocumentType, d.FileName, d.UploadedAt))
                .ToListAsync();

            return Ok(docs);
        }

        /// <summary>POST /api/my/documents/upload — upload a document (multipart/form-data).</summary>
        [HttpPost("upload")]
        [RequestSizeLimit(MaxFileSize + 4096)]
        public async Task<IActionResult> Upload([FromForm] string documentType, IFormFile? file)
        {
            if (!AllowedTypes.Contains(documentType))
                return BadRequest(new { message = "نوع المستند غير صحيح." });

            if (file == null || file.Length == 0)
                return BadRequest(new { message = "الرجاء اختيار ملف." });

            if (file.Length > MaxFileSize)
                return BadRequest(new { message = "حجم الملف يتجاوز 5 MB." });

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!AllowedExtensions.Contains(extension))
                return BadRequest(new { message = "صيغة الملف غير مدعومة. المسموح: JPG، PNG، PDF." });

            var travelerId = await ResolveMyTravelerIdAsync();
            if (travelerId == null)
                return BadRequest(new { message = "لم يتم العثور على سجل مسافر مرتبط بحسابك." });

            var uploadsFolder = Path.Combine(
                _environment.WebRootPath, "uploads", "documents", travelerId.ToString()!);
            Directory.CreateDirectory(uploadsFolder);

            var safeFileName = Guid.NewGuid() + extension;
            var filePath = Path.Combine(uploadsFolder, safeFileName);

            using (var stream = new FileStream(filePath, FileMode.Create))
                await file.CopyToAsync(stream);

            var relativePath = $"/uploads/documents/{travelerId}/{safeFileName}";

            var document = new TravelerDocument
            {
                TravelerId = (int)travelerId,
                DocumentType = documentType,
                FileName = Path.GetFileName(file.FileName),
                FilePath = relativePath,
                UploadedAt = DateTime.UtcNow,
                IsDeleted = false
            };

            _context.TravelerDocuments.Add(document);
            await _context.SaveChangesAsync();

            return Ok(new DocumentDto(document.Id, document.DocumentType, document.FileName, document.UploadedAt));
        }

        private async Task<int?> ResolveMyTravelerIdAsync()
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null) return null;

            var bookingTraveler = await _context.Set<Booking>()
                .AsNoTracking()
                .Where(b => b.UserId == userId && b.Status != BookingStatuses.Cancelled)
                .OrderByDescending(b => b.CreatedAt)
                .SelectMany(b => b.Travelers)
                .Where(bt => bt.Kind == "adult")
                .FirstOrDefaultAsync();

            return bookingTraveler?.TravelerId;
        }
    }
}
