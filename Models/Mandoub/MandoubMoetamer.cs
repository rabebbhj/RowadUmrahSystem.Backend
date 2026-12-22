namespace RowadUmrahSystem.Web.Models.Mandoub;

/// <summary>
/// Lien entre un mandoub et un mo3tamer qu'il a ajouté depuis son app.
/// La création de cet enregistrement déclenche le crédit de +4 KD au mandoub.
/// </summary>
public class MandoubMoetamer
{
    public int Id { get; set; }

    public int MandoubProfileId { get; set; }

    /// <summary>UserId du mo3tamer (ApplicationUser) créé par le mandoub.</summary>
    public string UserId { get; set; } = string.Empty;

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
