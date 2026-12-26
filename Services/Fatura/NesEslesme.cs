using System.Xml;
using System.Xml.Linq;
using System.Globalization;

namespace api_kiralama.Services.Fatura;

public static class NesEslesme
{
    // Only bind the remote document addressed by our original ETTN.
    public static bool Ayni(FaturaKaydi f,string number,byte[] content)
    {
        try
        {
            using var stream=new MemoryStream(content);
            using var reader=XmlReader.Create(stream,new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=24000000});
            var x=XElement.Load(reader);
            XNamespace b="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
            XNamespace a="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
            var v=FaturaServisi.Veri(f);
            bool Party(string field,string id)=>x.Element(a+field)?.Element(a+"Party")?.Elements(a+"PartyIdentification")
                .Select(y=>y.Element(b+"ID")).Any(e=>e?.Value==id&&(string?)e.Attribute("schemeID")==(id.Length==10?"VKN":"TCKN"))==true;
            var lines=x.Elements(a+"InvoiceLine").ToArray();
            bool Amount(XElement? el,decimal expected)=>el!=null&&(string?)el.Attribute("currencyID")=="TRY"&&
                decimal.TryParse(el.Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)&&n==expected;
            return x.Name=="{urn:oasis:names:specification:ubl:schema:xsd:Invoice-2}Invoice"&&
                Guid.TryParse(x.Element(b+"UUID")?.Value,out var ettn)&&ettn==f.ETTN&&
                number.StartsWith(v.Seri,StringComparison.Ordinal)&&x.Element(b+"ID")?.Value==number&&
                x.Element(b+"IssueDate")?.Value==f.Tarih.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)&&
                x.Element(b+"ProfileID")?.Value==v.Profil&&x.Element(b+"InvoiceTypeCode")?.Value=="SATIS"&&
                Party("AccountingCustomerParty",v.Istek.Alici.Kimlik)&&Party("AccountingSupplierParty",f.SaticiNo)&&
                Amount(x.Element(a+"LegalMonetaryTotal")?.Element(b+"PayableAmount"),f.Toplam)&&
                Amount(x.Element(a+"TaxTotal")?.Element(b+"TaxAmount"),f.Kdv)&&lines.Length==1&&
                lines[0].Element(a+"Item")?.Element(b+"Name")?.Value==v.Hizmet;
        }
        catch(XmlException){return false;}
    }
}
