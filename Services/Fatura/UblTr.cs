using System.Globalization;
using System.Xml.Linq;

namespace api_kiralama.Services.Fatura;

// Unsigned UBL-TR. NES allocates the sequence number from the configured series,
// applies its template and performs the qualified signature/seal.
public static class UblTr
{
    static readonly XNamespace C = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    static readonly XNamespace A = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    static readonly XNamespace I = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    static XElement B(string name, object value) => new(C + name, value);
    static XElement Grup(string name, params object?[] items) => new(A + name, items);
    static XElement Para(string name, decimal value) => new(C + name, new XAttribute("currencyID","TRY"),
        value.ToString("0.00", CultureInfo.InvariantCulture));
    static string Tarih(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static XElement Kimlik(Taraf t) => Grup("PartyIdentification",new XElement(C+"ID",
        new XAttribute("schemeID",t.Kimlik.Length == 10 ? "VKN" : "TCKN"), t.Kimlik));
    static XElement Adres(Taraf t) => Grup("PostalAddress", B("StreetName",t.Adres),
        B("CitySubdivisionName",t.Ilce), B("CityName",t.Il),
        Grup("Country",B("IdentificationCode","TR"),B("Name","Türkiye")));
    static XElement Kisi(Taraf t) => Grup("Party", Kimlik(t),
        t.Kimlik.Length == 10 ? Grup("PartyName",B("Name",t.Unvan!)) : null, Adres(t),
        string.IsNullOrWhiteSpace(t.VergiDairesi) ? null :
            Grup("PartyTaxScheme",Grup("TaxScheme", B("Name",t.VergiDairesi))),
        string.IsNullOrWhiteSpace(t.Eposta) ? null : Grup("Contact",B("ElectronicMail",t.Eposta)),
        t.Kimlik.Length == 11 ? Grup("Person",B("FirstName",t.Ad!),B("FamilyName",t.Soyad!)) : null);

    static XElement Vergi(FaturaKaydi f) => Grup("TaxTotal", Para("TaxAmount",f.Kdv),
        Grup("TaxSubtotal",Para("TaxableAmount",f.Matrah),Para("TaxAmount",f.Kdv),
            B("CalculationSequenceNumeric",1),B("Percent",f.KdvOrani),
            Grup("TaxCategory",Grup("TaxScheme",B("Name","KDV"),B("TaxTypeCode","0015")))));

    static IEnumerable<XElement> Ekler(FaturaAnlik v, string date)
    {
        XElement Ek(string code,string id) => Grup("AdditionalDocumentReference",
            B("ID",id),B("IssueDate",date),B("DocumentTypeCode",code));
        if (v.Profil=="EARSIVFATURA") yield return Ek("SEND_TYPE","ELEKTRONIK");
        if (v.Istek.Internet is not {} w) yield break;
        yield return Ek("IS_INTERNET","");
        yield return Ek("INT_WEBSITE",w.Site);
        yield return Ek("INT_PAYMENT_METHOD",w.OdemeSekli);
        if(w.OdemeSekli=="ODEMEARACISI") yield return Ek("INT_PAYMENT_METHOD_NAME",w.Araci!);
        yield return Ek("INT_PAYMENTDATE",Tarih(w.OdemeTarihi));
        yield return Ek("INT_TRANSPORT_DATE",Tarih(v.Istek.HizmetTarihi));
    }

    public static string Olustur(FaturaKaydi f,FaturaAnlik v)
    {
        var tarih = Tarih(f.Tarih);
        var t = v.Istek;
        var w = t.Internet;
        var doc = new XElement(I+"Invoice",
            new XAttribute(XNamespace.Xmlns+"cac",A),new XAttribute(XNamespace.Xmlns+"cbc",C),
            B("UBLVersionID","2.1"),B("CustomizationID","TR1.2"),B("ProfileID",v.Profil),
            B("ID",v.Seri),B("CopyIndicator",false),B("UUID",f.ETTN.ToString("D")),
            B("IssueDate",tarih),B("IssueTime",Dogrula.Simdi.ToString("HH:mm:ss",CultureInfo.InvariantCulture)),
            B("InvoiceTypeCode","SATIS"),
            B("Note",$"Hizmet tarihi {Tarih(t.HizmetTarihi)}"),
            f.RezervasyonId is int id ? B("Note",$"Rezervasyon #{id}") : null,
            string.IsNullOrWhiteSpace(t.Not) ? null : B("Note",t.Not),
            w == null ? null : B("Note",$"Bu satış internet üzerinden yapılmıştır. {w.Site} / {w.OdemeSekli} {w.Araci} / {Tarih(w.OdemeTarihi)}"),
            B("DocumentCurrencyCode","TRY"), B("LineCountNumeric",1),Ekler(v,tarih),
            Grup("Signature",
                new XElement(C+"ID",new XAttribute("schemeID","VKN_TCKN"),v.Satici.Kimlik),
                Grup("SignatoryParty",Kimlik(v.Satici),Adres(v.Satici)),
                Grup("DigitalSignatureAttachment",Grup("ExternalReference",B("URI",$"#Signature_{f.ETTN:D}")))),
            Grup("AccountingSupplierParty",Kisi(v.Satici)),Grup("AccountingCustomerParty",Kisi(t.Alici)),
            Vergi(f),Grup("LegalMonetaryTotal",Para("LineExtensionAmount",f.Matrah),
                Para("TaxExclusiveAmount",f.Matrah),Para("TaxInclusiveAmount",f.Toplam),
                Para("AllowanceTotalAmount",0),Para("PayableAmount",f.Toplam)),
            Grup("InvoiceLine", B("ID","1"), new XElement(C+"InvoicedQuantity",new XAttribute("unitCode","C62"),1),
                Para("LineExtensionAmount",f.Matrah),Vergi(f),Grup("Item",B("Name",v.Hizmet)),
                Grup("Price",Para("PriceAmount",f.Matrah))));
        return doc.ToString(SaveOptions.DisableFormatting);
    }
}
