using System.Xml.Linq;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class PrintTicketXmlTests
{
    private static readonly XNamespace Epson = "http://schema.epson.net/printschema/business/v100";
    private static readonly XNamespace Psk = PrintTicketXml.Psk;

    private const string Capabilities = """
        <psf:PrintCapabilities version="1"
            xmlns:psf="http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework"
            xmlns:psk="http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords"
            xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
            xmlns:xsd="http://www.w3.org/2001/XMLSchema"
            xmlns:ns0000="http://schema.epson.net/printschema/business/v100">
          <psf:Feature name="psk:PageInputBin">
            <psf:Property name="psk:DisplayName"><psf:Value xsi:type="xsd:string">Origine carta</psf:Value></psf:Property>
            <psf:Option name="ns0000:AutoSelect">
              <psf:Property name="psk:DisplayName"><psf:Value xsi:type="xsd:string">Auto</psf:Value></psf:Property>
            </psf:Option>
            <psf:Option name="ns0000:RearManualFeeder">
              <psf:Property name="psk:DisplayName"><psf:Value xsi:type="xsd:string">Aliment. poster.</psf:Value></psf:Property>
            </psf:Option>
          </psf:Feature>
          <psf:Feature name="psk:PageMediaSize">
            <psf:Option name="psk:ISOA4" />
          </psf:Feature>
          <psf:Feature name="psk:PageBorderless">
            <psf:Option name="psk:None" />
            <psf:Option name="psk:Borderless" />
          </psf:Feature>
          <psf:Feature name="psk:JobNUpAllDocumentsContiguously">
            <psf:Option><psf:ScoredProperty name="psk:PagesPerSheet"><psf:Value xsi:type="xsd:integer">1</psf:Value></psf:ScoredProperty></psf:Option>
            <psf:Option><psf:ScoredProperty name="psk:PagesPerSheet"><psf:Value xsi:type="xsd:integer">2</psf:Value></psf:ScoredProperty></psf:Option>
          </psf:Feature>
          <psf:Feature name="psk:JobDuplexAllDocumentsContiguously">
            <psf:Option name="psk:OneSided" />
            <psf:Option name="psk:TwoSidedLongEdge" />
          </psf:Feature>
        </psf:PrintCapabilities>
        """;

    [Fact]
    public void UserEditable_KeepsOnlyDriverFeaturesWithChoices()
    {
        var features = PrintTicketXml.UserEditable(PrintTicketXml.ParseCapabilities(Capabilities));

        Assert.Equal([Psk + "PageInputBin", PrintTicketXml.Duplex], features.Select(f => f.Name));
        var bin = features[0];
        Assert.Equal("Origine carta", bin.DisplayName);
        Assert.Equal(Epson + "RearManualFeeder", bin.Options[1].Name);
        Assert.Equal("Aliment. poster.", bin.Options[1].DisplayName);
    }

    [Fact]
    public void ReadSelections_ResolvesPrefixesPerDocument()
    {
        var ticket = """
            <psf:PrintTicket version="1"
                xmlns:psf="http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework"
                xmlns:psk="http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords"
                xmlns:x="http://schema.epson.net/printschema/business/v100">
              <psf:Feature name="psk:PageInputBin"><psf:Option name="x:RearManualFeeder" /></psf:Feature>
            </psf:PrintTicket>
            """;

        var selections = PrintTicketXml.ReadSelections(ticket);

        Assert.Equal(Epson + "RearManualFeeder", selections[Psk + "PageInputBin"]);
    }

    [Fact]
    public void BuildDelta_RoundTripsMixedNamespaces()
    {
        var map = new Dictionary<XName, XName>
        {
            [Psk + "PageInputBin"] = Epson + "RearManualFeeder",
            [Psk + "PageMediaType"] = Psk + "PhotographicMatte",
            [Epson + "PageFixRedEye"] = Epson + "Off",
        };

        Assert.Equal(map, PrintTicketXml.ReadSelections(PrintTicketXml.BuildDelta(map)));
    }

    [Fact]
    public void ForcedSelections_OnlyIncludesSupportedOptions()
    {
        var capabilities = PrintTicketXml.ParseCapabilities(Capabilities);

        var letter = PrintTicketXml.ForcedSelections(letter: true, landscape: true, capabilities);
        Assert.False(letter.ContainsKey(Psk + "PageMediaSize"));
        Assert.False(letter.ContainsKey(Psk + "PageOrientation"));
        Assert.Equal(Psk + "None", letter[Psk + "PageBorderless"]);

        var a4 = PrintTicketXml.ForcedSelections(letter: false, landscape: false, capabilities);
        Assert.Equal(Psk + "ISOA4", a4[Psk + "PageMediaSize"]);
    }
}
