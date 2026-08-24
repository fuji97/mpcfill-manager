namespace MpcOrderManager.Autofill;

public sealed record TargetSiteDefinition(string BaseUrl, string StartingRoute, bool SupportsFoil,
    IReadOnlyDictionary<string, string> CardstockNames, string SavedText = "Saved successfully")
{
    public string Url(string route) => $"{BaseUrl}/{route}";
    public string StartingUrl => Url(StartingRoute);
    public string LoginUrl => Url("login.aspx");
    public string SavedProjectsUrl => Url("design/dn_temporary_designes.aspx");
    public string PersonalizeUrl => Url("products/pro_item_process_flow.aspx");
    public string InsertFrontsUrl => Url("products/playingcard/design/dn_playingcards_front_dynamic.aspx");
}

public static class TargetSites
{
    private static readonly IReadOnlyDictionary<string, string> MpcStocks = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["(S27) Smooth"] = "(S27) Smooth", ["(S30) Standard Smooth"] = "(S30) Standard Smooth",
        ["(S33) Superior Smooth"] = "(S33) Superior Smooth", ["(M31) Linen"] = "(M31) Linen", ["(P10) Plastic"] = "(P10) Plastic"
    };
    private static readonly IReadOnlyDictionary<string, string> StudioStocks = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["(S30) Standard Smooth"] = "Standard (smooth)", ["(S33) Superior Smooth"] = "Superior (smooth)",
        ["(M31) Linen"] = "Premium (linen)", ["(P10) Plastic"] = "Plastic (100%)"
    };

    public static TargetSiteDefinition For(AutofillTargetSite target) => target switch
    {
        AutofillTargetSite.MakePlayingCards => new("https://www.makeplayingcards.com", "design/custom-blank-card.html", true, MpcStocks),
        AutofillTargetSite.PrinterStudio => new("https://www.printerstudio.com", "personalized/custom-playing-cards-blank-cards.html", false, StudioStocks),
        AutofillTargetSite.PrinterStudioUK => new("https://www.printerstudio.co.uk", "personalised/custom-playing-cards-blank-cards.html", false, StudioStocks),
        AutofillTargetSite.PrinterStudioDE => new("https://www.printerstudio.de", "machen/blanko-spielkarten-63x88mm-personalisieren.html", false,
            new Dictionary<string, string>(StudioStocks) { ["(S30) Standard Smooth"] = "Standard (glatt)", ["(S33) Superior Smooth"] = "Super (glatt)", ["(M31) Linen"] = "Premium (linen)", ["(P10) Plastic"] = "Kunststoff" }, "Speicherung erfolgreich"),
        AutofillTargetSite.PrinterStudioES => new("https://www.printerstudio.es", "personalizado/tarjetas-personalizadas-en-blanco.html", false,
            new Dictionary<string, string>(StudioStocks) { ["(S30) Standard Smooth"] = "Estándar (suave)", ["(S33) Superior Smooth"] = "Superior (suave)", ["(M31) Linen"] = "De priméra calidad (lino)", ["(P10) Plastic"] = "Plástico (suave)" }, "Guardado satisfactoriamente"),
        AutofillTargetSite.PrinterStudioFR => new("https://www.printerstudio.fr", "personnalise/cartes-de-jeu-sur-mesure-cartes-blanches.html", false,
            new Dictionary<string, string>(StudioStocks) { ["(S30) Standard Smooth"] = "Standard (lisse)", ["(S33) Superior Smooth"] = "Supérieur (lisse)", ["(M31) Linen"] = "Premium (lin)", ["(P10) Plastic"] = "Plastique (100%)" }, "Enregistré avec succès"),
        _ => throw new ArgumentOutOfRangeException(nameof(target))
    };
}
