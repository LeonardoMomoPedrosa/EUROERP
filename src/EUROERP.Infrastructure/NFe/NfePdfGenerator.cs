using System.Data;
using System.Globalization;
using System.Text;
using System.Xml;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Dapper;
using Microsoft.Extensions.Configuration;
using ZXing.ImageSharp;
using ZXing.Common;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Formats.Png;

namespace EUROERP.Infrastructure.NFe;

public interface INfePdfGenerator
{
    Task GeneratePdfAsync(int orderId, string chave, string nfeProcXmlPath, string pdfOutputPath, CancellationToken cancellationToken = default);
}

public class NfePdfGenerator : INfePdfGenerator
{
    private readonly IConfiguration _configuration;
    private readonly IDbConnection _connection;
    private const string NsNfe = "http://www.portalfiscal.inf.br/nfe";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Quando true, desenha linhas e rótulos [ Seção N ] entre blocos para facilitar ajustes. Definir false na versão final.</summary>
    private const bool ShowSectionMarkers = false;

    public NfePdfGenerator(IConfiguration configuration, IDbConnection connection)
    {
        _configuration = configuration;
        _connection = connection;
    }

    public async Task GeneratePdfAsync(int orderId, string chave, string nfeProcXmlPath, string pdfOutputPath, CancellationToken cancellationToken = default)
    {
        var eurobusAdic = await LoadEurobusAdicAsync(orderId, cancellationToken).ConfigureAwait(false);

        await Task.Run(() =>
        {
            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.EnableDebugging = true;
            var data = LoadDanfeDataFromXml(nfeProcXmlPath, chave);
            if (data == null)
            {
                GenerateFallbackPdf(chave, orderId, pdfOutputPath);
                return;
            }

            var logoPath = DanfeLogoPathResolver.Resolve(_configuration);
            var doc = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(595, 842); // A4
                    page.Margin(28);
                    page.DefaultTextStyle(x => x.FontSize(8).FontFamily("Helvetica"));

                    page.Header().Column(_ => { });

                    // ----- Content: canhoto no topo, depois DANFE e resto -----
                    page.Content().Column(content =>
                    {
                        // Seção 1: Canhoto destacável (no content para não estourar limite de altura do header)
                        content.Item().Row(row =>
                        {
                            row.RelativeItem(4).Border(0.5f).Padding(4).Column(col =>
                            {
                                col.Item().DefaultTextStyle(x => x.FontSize(6)).Text(text =>
                                {
                                    text.Span("RECEBEMOS DE ").Bold();
                                    text.Span(data.EmitenteRazaoSocial);
                                    text.Span(" OS PRODUTOS E/OU SERVIÇOS CONSTANTES DA NOTA FISCAL ELETRÔNICA INDICADA AO LADO. ");
                                    text.Span($"EMISSÃO: {data.DhEmi} VALOR TOTAL R$ {data.VNf} DESTINATÁRIO: ");
                                    text.Span(data.DestNome);
                                    text.Span($" {data.DestEndereco} {data.DestBairro} {data.DestMunicipio} - {data.DestUf}");
                                });
                                col.Item().PaddingTop(4).BorderTop(0.5f).PaddingTop(3).Row(r =>
                                {
                                    r.RelativeItem().Column(c =>
                                    {
                                        c.Item().Text("DATA DO RECEBIMENTO").Bold().FontSize(6);
                                        c.Item().PaddingTop(1).MinHeight(14);
                                    });
                                    r.RelativeItem().Column(c =>
                                    {
                                        c.Item().Text("IDENTIFICAÇÃO E ASSINATURA DO RECEBEDOR").Bold().FontSize(6);
                                        c.Item().PaddingTop(1).MinHeight(14);
                                    });
                                });
                            });
                            row.RelativeItem(1).Border(0.5f).BorderLeft(0.5f).Padding(4).Column(c =>
                            {
                                c.Item().AlignCenter().Text("NF-e").Bold().FontSize(11);
                                c.Item().PaddingTop(2).AlignCenter().Text($"N° {FormatNfeNumberForCanhoto(data.NNF)}").Bold().FontSize(9);
                                c.Item().AlignCenter().Text($"Série {data.Serie.PadLeft(3, '0')}").Bold().FontSize(9);
                            });
                        });
                        content.Item().PaddingTop(3).AlignCenter().Text(" - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - -  ").FontSize(6).FontColor(Colors.Grey.Medium);
                        // Seção 2: layout em grid como no modelo (3 colunas em cima, 5 embaixo)
                        content.Item().PaddingTop(6).Column(sec2 =>
                        {
                            // Faixa superior: Emitente | DANFE | Chave de acesso (com espaço para código de barras)
                            sec2.Item().Row(r1 =>
                            {
                                r1.RelativeItem(2).Border(0.5f).Padding(6).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("IDENTIFICAÇÃO DO EMITENTE").Bold().FontSize(6);
                                    col.Item().PaddingTop(7).AlignCenter();
                                    if (!string.IsNullOrEmpty(logoPath) && File.Exists(logoPath))
                                        col.Item().AlignCenter().Width(117).Height(26).Image(logoPath);
                                    else
                                        col.Item().Height(40).Placeholder();
                                    col.Item().PaddingTop(0).AlignCenter().Text(data.EmitenteRazaoSocial).Bold().FontSize(7);
                                    col.Item().AlignCenter().Text(data.EmitenteEndereco).FontSize(6);
                                    col.Item().AlignCenter().Text(data.EmitenteBairroCep).FontSize(6);
                                    col.Item().AlignCenter().Text(data.EmitenteMunicipioUfFone).FontSize(6);
                                });
                                r1.ConstantItem(115).Border(0.5f).Padding(6).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("DANFE").Bold().FontSize(14);
                                    col.Item().AlignCenter().Text("Documento Auxiliar da Nota Fiscal Eletrônica").FontSize(6);
                                    col.Item().PaddingTop(12).AlignCenter().AlignMiddle().Row(r =>
                                    {
                                        r.ConstantItem(72).AlignMiddle().Column(entradaSaida =>
                                        {
                                            entradaSaida.Item().AlignCenter().Text("0 - ENTRADA").FontSize(7);
                                            entradaSaida.Item().AlignCenter().Text("1 - SAÍDA").FontSize(7);
                                        });
                                        r.ConstantItem(6);
                                        r.ConstantItem(18).Border(0.5f).AlignCenter().AlignMiddle().Text(data.TpNF == 0 ? "0" : "1").Bold().FontSize(9);
                                    });
                                    col.Item().PaddingTop(4).AlignCenter().Text($"N° {FormatNfeNumberForCanhoto(data.NNF)}").Bold().FontSize(10);
                                    col.Item().AlignCenter().Text($"Série {data.Serie.PadLeft(3, '0')}  Folha 1/1").FontSize(7);
                                });
                                r1.RelativeItem(3).Border(0.5f).Padding(6).Column(col =>
                                {
                                    col.Item().PaddingTop(12);
                                    var barcodePng = TryGetChaveBarcodePng(chave);
                                    if (barcodePng != null && barcodePng.Length > 0)
                                    {
                                        col.Item().AlignCenter().Width(220).Height(45).Image(barcodePng).FitArea();
                                    }
                                    else
                                    {
                                        col.Item().Height(45).AlignCenter().AlignMiddle();
                                    }
                                    col.Item().PaddingTop(2).AlignCenter().Text("CHAVE DE ACESSO").Bold().FontSize(7);
                                    col.Item().PaddingTop(2).AlignCenter().Text(FormatChaveForDisplay(chave)).Bold().FontSize(8);
                                    col.Item().PaddingTop(4).AlignCenter().Text("Consulta de autenticidade no portal nacional da NF-e").FontSize(5);
                                    col.Item().AlignCenter().Text("www.nfe.fazenda.gov.br/portal ou no site da Sefaz Autorizadora").FontSize(5);
                                });
                            });
                            // Faixa inferior: Natureza | Protocolo | IE | IE Subst + CNPJ
                            sec2.Item().PaddingTop(0).Row(r2 =>
                            {
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("NATUREZA DA OPERAÇÃO").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).AlignCenter().Text(data.NatOp).Bold().FontSize(9);
                                });
                                r2.RelativeItem(2).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("PROTOCOLO DE AUTORIZAÇÃO DE USO").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).AlignCenter().Text($"{data.NProt} - {data.DhRecbto}").Bold().FontSize(8);
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("INSCRIÇÃO ESTADUAL").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).AlignCenter().Text(data.EmitenteIE).Bold().FontSize(8);
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("INSCRIÇÃO ESTADUAL DO SUBST. TRIBUT.").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).AlignCenter().Text("").FontSize(8);
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignCenter().Text("CNPJ").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).AlignCenter().Text(FormatCnpj(data.EmitenteCnpj)).Bold().FontSize(8);
                                });
                            });
                            // NT 2026.010 — CRT + reserva do tipo de regime de apuração IBS/CBS
                            sec2.Item().PaddingTop(0).Row(r3 =>
                            {
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignLeft().Text("CÓDIGO DO REGIME TRIBUTÁRIO").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).Text(FormatCrtLabel(data.Crt)).Bold().FontSize(7);
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().AlignLeft().Text("TIPO DE REGIME DE APURAÇÃO DO IBS E DA CBS").Bold().FontSize(5);
                                    col.Item().PaddingTop(2).Text(data.TipoRegimeApuracaoIbsCbs).FontSize(7);
                                });
                            });
                        });

                        // Destinatário / Remetente — uma caixa por campo, rótulo flutuando acima (como na Seção 2)
                        content.Item().PaddingTop(6).Column(destCol =>
                        {
                            destCol.Item().Text("DESTINATÁRIO / REMETENTE").Bold().FontSize(6);
                            destCol.Item().PaddingTop(2).Row(r1 =>
                            {
                                r1.RelativeItem(2).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("NOME / RAZÃO SOCIAL").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestNome).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("CNPJ / CPF").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestCpfCnpj).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("DATA DE EMISSÃO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DhEmi).FontSize(6).Bold();
                                });
                            });
                            destCol.Item().PaddingTop(0).Row(r2 =>
                            {
                                r2.RelativeItem(2).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("ENDEREÇO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestEndereco).FontSize(6).Bold();
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("BAIRRO / DISTRITO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestBairro).FontSize(6).Bold();
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("CEP").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestCep).FontSize(6).Bold();
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("DATA DE SAÍDA").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(DateFromDh(data.DhSaiEnt)).FontSize(6).Bold();
                                });
                            });
                            destCol.Item().PaddingTop(0).Row(r3 =>
                            {
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("MUNICÍPIO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestMunicipio).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("UF").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestUf).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("FONE / FAX").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(string.IsNullOrEmpty(data.DestFone) ? "" : $"({data.DestFone})").FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("INSCRIÇÃO ESTADUAL").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.DestIE ?? "").FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("HORA DE SAÍDA").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(TimeFromDh(data.DhSaiEnt)).FontSize(6).Bold();
                                });
                            });
                        });

                        // NT 2026.010 — totais: produtos/nota, ICMS/IPI, IBS/CBS/IS (sem PIS/COFINS no DANFE)
                        content.Item().PaddingTop(6).Column(impostoCol =>
                        {
                            impostoCol.Item().AlignLeft().Text("TOTAL DOS PRODUTOS E TOTAL DA NOTA").Bold().FontSize(6);
                            impostoCol.Item().PaddingTop(2).Row(r1 =>
                            {
                                TaxBox(r1, "VALOR TOTAL DOS PRODUTOS", data.VProd);
                                TaxBox(r1, "VALOR DO FRETE", data.VFrete);
                                TaxBox(r1, "VALOR DO SEGURO", data.VSeg);
                                TaxBox(r1, "DESCONTO", data.VDesc);
                                TaxBox(r1, "OUTRAS DESPESAS", data.VOutro);
                                TaxBox(r1, "VALOR TOTAL DA NOTA", data.VNf);
                            });

                            impostoCol.Item().PaddingTop(4).AlignLeft().Text("TOTAL DO ICMS / IPI").Bold().FontSize(6);
                            impostoCol.Item().PaddingTop(2).Row(r2 =>
                            {
                                TaxBox(r2, "BASE DE CÁLCULO DO ICMS", data.VBc);
                                TaxBox(r2, "VALOR DO ICMS", data.VIcms);
                                TaxBox(r2, "BASE DE CÁLCULO DO ICMS ST", data.VBcst);
                                TaxBox(r2, "VALOR DO ICMS ST", data.VSt);
                                TaxBox(r2, "VALOR DO IPI", data.VIpi);
                            });
                            if (HasMoney(data.VFcp) || HasMoney(data.VFcpSt) || HasMoney(data.VIcmsUfDest) || HasMoney(data.VFcpUfDest))
                            {
                                impostoCol.Item().PaddingTop(0).Row(r2b =>
                                {
                                    if (HasMoney(data.VFcp)) TaxBox(r2b, "VALOR DO FCP", data.VFcp);
                                    if (HasMoney(data.VFcpSt)) TaxBox(r2b, "VALOR DO FCP RETIDO POR ST", data.VFcpSt);
                                    if (HasMoney(data.VIcmsUfDest)) TaxBox(r2b, "VALOR DO DIFAL NA UF DE DESTINO", data.VIcmsUfDest);
                                    if (HasMoney(data.VFcpUfDest)) TaxBox(r2b, "VALOR DO FCP NA UF DE DESTINO", data.VFcpUfDest);
                                });
                            }

                            impostoCol.Item().PaddingTop(4).AlignLeft().Text("TOTAL DO IBS / CBS / IS").Bold().FontSize(6);
                            impostoCol.Item().PaddingTop(2).Row(r3 =>
                            {
                                TaxBox(r3, "VALOR DA CBS", data.VCbs);
                                TaxBox(r3, "VALOR DO IBS UF", data.VIbsUf);
                                TaxBox(r3, "VALOR DO IBS MUNICÍPIO", data.VIbsMun);
                                TaxBox(r3, "VALOR DO IMPOSTO SELETIVO", data.VIs);
                            });
                            if (HasMoney(data.VIbsMono) || HasMoney(data.VCbsMono) || HasMoney(data.VIbsMonoReten) || HasMoney(data.VCbsMonoReten))
                            {
                                impostoCol.Item().PaddingTop(0).Row(r3b =>
                                {
                                    if (HasMoney(data.VIbsMono)) TaxBox(r3b, "VALOR DO IBS MONOFÁSICO", data.VIbsMono);
                                    if (HasMoney(data.VCbsMono)) TaxBox(r3b, "VALOR DA CBS MONOFÁSICA", data.VCbsMono);
                                    if (HasMoney(data.VIbsMonoReten)) TaxBox(r3b, "VALOR DO IBS MONOFÁSICO POR RETENÇÃO", data.VIbsMonoReten);
                                    if (HasMoney(data.VCbsMonoReten)) TaxBox(r3b, "VALOR DA CBS MONOFÁSICA POR RETENÇÃO", data.VCbsMonoReten);
                                });
                            }
                        });

                        // Transportador / Volumes — uma caixa por campo, rótulo à esquerda acima (como no anexo)
                        content.Item().PaddingTop(6).Column(transpCol =>
                        {
                            transpCol.Item().AlignLeft().Text("TRANSPORTADOR / VOLUMES TRANSPORTADOS").Bold().FontSize(6);
                            transpCol.Item().PaddingTop(2).Row(r1 =>
                            {
                                r1.RelativeItem(2).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("NOME / RAZÃO SOCIAL").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspNome).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("FRETE POR CONTA").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspModFreteDesc).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("CÓDIGO ANTT").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspCodAntt).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("PLACA DO VEÍCULO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspPlaca).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("UF").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspPlacaUf).FontSize(6).Bold();
                                });
                                r1.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("CNPJ / CPF").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspCnpjCpf).FontSize(6).Bold();
                                });
                            });
                            transpCol.Item().PaddingTop(0).Row(r2 =>
                            {
                                r2.RelativeItem(2).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("ENDEREÇO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspEndereco).FontSize(6).Bold();
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("MUNICÍPIO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspMunicipio).FontSize(6).Bold();
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("UF").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspUf).FontSize(6).Bold();
                                });
                                r2.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("INSCRIÇÃO ESTADUAL").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.TranspIE).FontSize(6).Bold();
                                });
                            });
                            transpCol.Item().PaddingTop(0).Row(r3 =>
                            {
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("QUANTIDADE").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).AlignRight().Text(data.VolQty).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("ESPÉCIE").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.VolEsp).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("MARCA").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.VolMarca).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("NÚMERO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).Text(data.VolNumero).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("PESO BRUTO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).AlignRight().Text(data.VolPesoB).FontSize(6).Bold();
                                });
                                r3.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
                                {
                                    c.Item().AlignLeft().Text("PESO LÍQUIDO").Bold().FontSize(5);
                                    c.Item().PaddingTop(2).AlignRight().Text(data.VolPesoL).FontSize(6).Bold();
                                });
                            });
                        });

                        // NT 2026.010 — tabela vertical de referência (bases / alíquotas / valores empilhados)
                        content.Item().PaddingTop(6).Text("DADOS DOS PRODUTOS / SERVIÇOS").Bold().FontSize(6);
                        content.Item().PaddingTop(1).Table(prod =>
                        {
                            prod.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(3.2f); // DESCRIÇÃO + NCM/cClassTrib
                                c.RelativeColumn(0.7f); // CST / CFOP
                                c.RelativeColumn(0.85f); // QTD / UN
                                c.RelativeColumn(0.85f); // VLR UNIT
                                c.RelativeColumn(0.95f); // VLR TOTAL
                                c.RelativeColumn(1.6f); // BASES DE CÁLCULO
                                c.RelativeColumn(1.7f); // ALÍQUOTAS
                                c.RelativeColumn(1.9f); // VALOR DOS TRIBUTOS
                            });

                            prod.Header(h =>
                            {
                                h.Cell().Element(CellBorder).AlignCenter().Text("DESCRIÇÃO DO PRODUTO / SERVIÇO").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("CST / CFOP").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("QTD / UN").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("VLR UNIT").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("VLR TOTAL").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("BASES DE CÁLCULO").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("ALÍQUOTAS").FontSize(5).Bold();
                                h.Cell().Element(CellBorder).AlignCenter().Text("VALOR DOS TRIBUTOS").FontSize(5).Bold();
                            });

                            foreach (var item in data.Produtos)
                            {
                                var titulo = string.IsNullOrWhiteSpace(item.CProd)
                                    ? item.XProd
                                    : $"{item.CProd} - {item.XProd}";

                                prod.Cell().Element(CellBorder).Column(c =>
                                {
                                    c.Item().Text(titulo).FontSize(6);
                                    c.Item().PaddingTop(2).Text(text =>
                                    {
                                        text.Span("NCM ").FontSize(5).FontColor(Colors.Grey.Darken1);
                                        text.Span(item.Ncm).FontSize(5);
                                        text.Span("   cClassTrib ").FontSize(5).FontColor(Colors.Grey.Darken1);
                                        text.Span(item.CClassTrib).FontSize(5);
                                    });
                                });

                                prod.Cell().Element(CellBorder).Column(c =>
                                {
                                    c.Item().Text(text =>
                                    {
                                        text.Span("CST ").FontSize(5).FontColor(Colors.Grey.Darken1);
                                        text.Span(item.OrigemCsosn).FontSize(5);
                                    });
                                    c.Item().Text(text =>
                                    {
                                        text.Span("CFOP ").FontSize(5).FontColor(Colors.Grey.Darken1);
                                        text.Span(item.Cfop).FontSize(5);
                                    });
                                });

                                prod.Cell().Element(CellBorder).AlignCenter().AlignMiddle().Column(c =>
                                {
                                    c.Item().AlignCenter().Text(FormatDecimalPtBr(item.QCom, 4)).FontSize(6);
                                    c.Item().AlignCenter().Text(item.UCom).FontSize(5);
                                });

                                prod.Cell().Element(CellBorder).AlignRight().AlignMiddle()
                                    .Text(FmtMoney(item.VUnCom)).FontSize(6);
                                prod.Cell().Element(CellBorder).AlignRight().AlignMiddle()
                                    .Text(FmtMoney(item.VProd)).FontSize(6);

                                prod.Cell().Element(CellBorder).Column(c =>
                                {
                                    LabeledMoney(c, "ICMS", item.VBcIcms);
                                    LabeledMoney(c, "IBS / CBS", item.VBcIbsCbs);
                                    LabeledMoney(c, "IS", item.VBcIs);
                                    LabeledMoney(c, "IPI", item.VBcIpi);
                                });

                                prod.Cell().Element(CellBorder).Column(c =>
                                {
                                    c.Item().Row(r =>
                                    {
                                        r.RelativeItem().Element(inner => LabeledAliqInline(inner, "ICMS", item.PIcms));
                                        r.RelativeItem().Element(inner => LabeledAliqInline(inner, "CBS", item.PCbs));
                                    });
                                    c.Item().Row(r =>
                                    {
                                        r.RelativeItem().Element(inner => LabeledAliqInline(inner, "IBS UF", item.PIbsUf));
                                        r.RelativeItem().Element(inner => LabeledAliqInline(inner, "IPI", item.PIpi));
                                    });
                                    c.Item().Row(r =>
                                    {
                                        r.RelativeItem().Element(inner => LabeledAliqInline(inner, "IBS MUN.", item.PIbsMun));
                                        r.RelativeItem().Element(inner => LabeledAliqInline(inner, "IS", item.PIs));
                                    });
                                });

                                prod.Cell().Element(CellBorder).Column(c =>
                                {
                                    c.Item().Row(r =>
                                    {
                                        r.RelativeItem().Element(inner => LabeledMoneyInline(inner, "ICMS", item.VIcms));
                                        r.RelativeItem().Element(inner => LabeledMoneyInline(inner, "CBS", item.VCbs));
                                    });
                                    c.Item().Row(r =>
                                    {
                                        r.RelativeItem().Element(inner => LabeledMoneyInline(inner, "IBS UF", item.VIbsUf));
                                        r.RelativeItem().Element(inner => LabeledMoneyInline(inner, "IPI", item.VIpi));
                                    });
                                    c.Item().Row(r =>
                                    {
                                        r.RelativeItem().Element(inner => LabeledMoneyInline(inner, "IBS MUN.", item.VIbsMun));
                                        r.RelativeItem().Element(inner => LabeledMoneyInline(inner, "IS", item.VIs));
                                    });
                                });
                            }
                        });

                        // Seção 8: DADOS ADICIONAIS — título no canto; duas colunas separadas apenas por linha vertical
                        var infCompleta = BuildInformacoesComplementares(data, eurobusAdic);
                        content.Item().PaddingTop(6).Column(sec8 =>
                        {
                            sec8.Item().Text("DADOS ADICIONAIS").Bold().FontSize(6);
                            sec8.Item().PaddingTop(3).Border(0.5f).Row(r =>
                            {
                                r.RelativeItem(3).BorderRight(0.5f).Padding(4).Column(col =>
                                {
                                    col.Item().Text("INFORMAÇÕES COMPLEMENTARES").Bold().FontSize(6);
                                    if (!string.IsNullOrEmpty(infCompleta))
                                    {
                                        foreach (var line in infCompleta.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None))
                                        {
                                            if (!string.IsNullOrWhiteSpace(line))
                                                col.Item().PaddingTop(1).Text(line.Trim()).FontSize(6);
                                        }
                                    }
                                });
                                r.RelativeItem(1).Padding(4).Column(col => col.Item().Text("RESERVADO AO FISCO").Bold().FontSize(6));
                            });
                        });
                    });

                    // Footer removido — o texto "RECEBEMOS..." já está no canhoto no início do PDF
                    page.Footer().Column(_ => { });
                });
            });

            doc.GeneratePdf(pdfOutputPath);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static IContainer CellBorder(IContainer c) => c.Border(0.5f).Padding(3);

    private static void TaxBox(RowDescriptor row, string label, string? value)
    {
        row.RelativeItem(1).Border(0.5f).Padding(4).Column(c =>
        {
            c.Item().AlignLeft().Text(label).Bold().FontSize(5);
            c.Item().PaddingTop(2).AlignRight().Text(FmtMoney(value)).FontSize(6).Bold();
        });
    }

    private static void LabeledMoney(ColumnDescriptor col, string label, string? value)
    {
        col.Item().Text(text =>
        {
            text.Span($"{label} ").FontSize(4.5f).FontColor(Colors.Grey.Darken1);
            text.Span(BlankOr(FmtMoney(value), "0,00")).FontSize(5);
        });
    }

    private static void LabeledAliqInline(IContainer container, string label, string? value)
    {
        container.Text(text =>
        {
            text.Span($"{label} ").FontSize(4.5f).FontColor(Colors.Grey.Darken1);
            text.Span(BlankOr(FmtAliq(value), "0,00%")).FontSize(5);
        });
    }

    private static void LabeledMoneyInline(IContainer container, string label, string? value)
    {
        container.Text(text =>
        {
            text.Span($"{label} ").FontSize(4.5f).FontColor(Colors.Grey.Darken1);
            text.Span(BlankOr(FmtMoney(value), "0,00")).FontSize(5);
        });
    }

    private static string BlankOr(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static bool HasMoney(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Number, Inv, out var n) && n != 0m;
    }

    private static string FmtMoney(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : FormatDecimalPtBr(value);

    private static string FmtAliq(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var formatted = FormatDecimalPtBr(value, 2);
        return string.IsNullOrEmpty(formatted) ? "" : $"{formatted}%";
    }

    private static string FormatCrtLabel(string? crt) => crt?.Trim() switch
    {
        "1" => "1 - SIMPLES NACIONAL",
        "2" => "2 - SIMPLES NACIONAL - EXCESSO DE SUBLIMITE DE RECEITA BRUTA",
        "3" => "3 - REGIME NORMAL",
        "4" => "4 - MEI - SIMPLES NACIONAL",
        _ => string.IsNullOrWhiteSpace(crt) ? "" : crt.Trim()
    };

    /// <summary>Alíquota RTC: se gRed existir, usa pAliqEfet; senão a alíquota vigente.</summary>
    private static string GetRtcAliq(XmlElement? group, string pTag)
    {
        if (group == null) return "";
        var gRed = group.SelectSingleNode("*[local-name()='gRed']") as XmlElement;
        if (gRed != null)
        {
            var efet = gRed.SelectSingleNode("*[local-name()='pAliqEfet']")?.InnerText?.Trim();
            if (!string.IsNullOrEmpty(efet)) return efet;
        }
        return group.SelectSingleNode($"*[local-name()='{pTag}']")?.InnerText?.Trim() ?? "";
    }

    private static IContainer SectionSeparator(IContainer c, int sectionNumber)
    {
        if (ShowSectionMarkers)
        {
            c.Column(col =>
            {
                col.Item().PaddingTop(6).BorderBottom(1.5f).BorderColor(Colors.Blue.Medium).PaddingBottom(4);
                col.Item().AlignCenter().Text($"[ Seção {sectionNumber} ]").FontSize(7).Bold().FontColor(Colors.Blue.Medium);
            });
        }
        return c;
    }

    /// <summary>
    /// Informações complementares no DANFE como no legado Eurobus4 (NfePDFGenerator):
    /// "Venda para consumidor final.", Vencs das parcelas BTR, CAR_PROBLEM e OS/frota.
    /// Sem textos de peixes ornamentais / MPA / Simples Nacional do Aquanimal.
    /// </summary>
    private static string BuildInformacoesComplementares(DanfeData data, EurobusAdic adic)
    {
        if (data.TpNF != 1)
            return (data.InfAdic ?? "").Trim();

        var sb = new StringBuilder();
        var infAdic = (data.InfAdic ?? "").Trim();
        var infHasVenda = infAdic.Contains("Venda para consumidor final.", StringComparison.OrdinalIgnoreCase);
        var infHasVencs = infAdic.Contains("Vencs:", StringComparison.OrdinalIgnoreCase);

        if (!infHasVenda)
            sb.AppendLine("Venda para consumidor final.");

        if (!string.IsNullOrWhiteSpace(infAdic))
        {
            var display = infAdic
                .Replace(" Vencs:", "\nVencs:", StringComparison.OrdinalIgnoreCase)
                .Replace(" OS ", "\nOS ", StringComparison.Ordinal);
            foreach (var raw in display.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None))
            {
                foreach (var line in WrapLine(raw.Trim(), 120))
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        sb.AppendLine(line);
                }
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(adic.CarProblem))
            {
                foreach (var line in WrapLine(adic.CarProblem.Trim(), 130))
                    sb.AppendLine(line);
            }
            if (!string.IsNullOrWhiteSpace(adic.CarInfo))
                sb.AppendLine(adic.CarInfo.Trim());
        }

        if (!infHasVencs && adic.DueDates.Count > 0)
        {
            var venc = "Vencs: " + string.Join("  ", adic.DueDates.Select(d => d.ToString("dd/MM/yyyy", Inv)));
            foreach (var line in WrapLine(venc, 120))
                sb.AppendLine(line);
        }

        return sb.ToString().TrimEnd();
    }

    private async Task<EurobusAdic> LoadEurobusAdicAsync(int orderId, CancellationToken ct)
    {
        var result = new EurobusAdic();
        if (orderId <= 0) return result;

        const string vencSql = @"
            SELECT fbtrd.DUE_DATE AS DueDate
            FROM FINANCE_BTR_DETAIL fbtrd
            JOIN FINANCE_BTR fbtr ON fbtr.PKId = fbtrd.FINANCE_BTR_ID
            JOIN [ORDER] o ON o.BTR_ID = fbtr.PKId
            WHERE o.PKId = @OrderId
            ORDER BY fbtrd.TERM_NO";
        var dates = await _connection.QueryAsync<DateTime>(
            new CommandDefinition(vencSql, new { OrderId = orderId }, cancellationToken: ct)).ConfigureAwait(false);
        result.DueDates = dates.ToList();

        const string carSql = @"
            SELECT ISNULL(o.CAR_PROBLEM, '') AS CarProblem,
                   ISNULL(car.PLATE, '') AS CarPlate,
                   ISNULL(car.DESCRIPTION, '') AS CarDesc
            FROM [ORDER] o
            LEFT JOIN CAR car ON car.PKId = o.CAR_ID
            WHERE o.PKId = @OrderId";
        var row = await _connection.QuerySingleOrDefaultAsync<EurobusCarRow>(
            new CommandDefinition(carSql, new { OrderId = orderId }, cancellationToken: ct)).ConfigureAwait(false);
        if (row == null) return result;

        result.CarProblem = (row.CarProblem ?? "").Trim();
        var carLine = $"OS {orderId}";
        var plate = (row.CarPlate ?? "").Trim();
        var desc = (row.CarDesc ?? "").Trim();
        if (plate.Length > 0)
            carLine += $" - {desc} Placa: {plate}";
        else if (desc.Length > 0)
            carLine += $" - {desc}";
        result.CarInfo = carLine;
        return result;
    }

    private static IEnumerable<string> WrapLine(string text, int size)
    {
        if (string.IsNullOrEmpty(text) || size <= 0)
        {
            if (!string.IsNullOrEmpty(text))
                yield return text;
            yield break;
        }
        var remaining = text;
        while (remaining.Length > size)
        {
            yield return remaining[..size];
            remaining = remaining[size..];
        }
        if (remaining.Length > 0)
            yield return remaining;
    }

    private sealed class EurobusAdic
    {
        public List<DateTime> DueDates { get; set; } = new();
        public string CarProblem { get; set; } = "";
        public string CarInfo { get; set; } = "";
    }

    private sealed class EurobusCarRow
    {
        public string? CarProblem { get; set; }
        public string? CarPlate { get; set; }
        public string? CarDesc { get; set; }
    }

    private void GenerateFallbackPdf(string chave, int orderId, string pdfOutputPath)
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(595, 842);
                page.Margin(40);
                page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Helvetica"));
                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("DOCUMENTO AUXILIAR DA NOTA FISCAL ELETRÔNICA").Bold().FontSize(12);
                    col.Item().PaddingTop(8).Text(t => { t.Span("Chave de acesso: ").Bold(); t.Span(chave); });
                    col.Item().PaddingTop(4).Text(FormatChaveForDisplay(chave)).FontSize(8);
                });
                page.Content().PaddingVertical(20).Column(col =>
                {
                    col.Item().Text($"Pedido: {orderId}");
                    col.Item().PaddingTop(8).Text("Consulte a chave de acesso em https://portalsped.fazenda.mg.gov.br/ ou no site da SEFAZ do seu estado.");
                });
                page.Footer().AlignCenter().Text(t => { t.Span("Página "); t.CurrentPageNumber(); });
            });
        });
        doc.GeneratePdf(pdfOutputPath);
    }

    private static DanfeData? LoadDanfeDataFromXml(string nfeProcXmlPath, string chave)
    {
        if (!File.Exists(nfeProcXmlPath)) return null;
        var doc = new XmlDocument();
        try
        {
            doc.Load(nfeProcXmlPath);
        }
        catch
        {
            return null;
        }

        var nfe = doc.DocumentElement?.SelectSingleNode("*[local-name()='NFe']") as XmlElement;
        var infNFe = nfe?.SelectSingleNode("*[local-name()='infNFe']") as XmlElement;
        var protNFe = doc.DocumentElement?.SelectSingleNode("*[local-name()='protNFe']") as XmlElement;
        var infProt = protNFe?.SelectSingleNode("*[local-name()='infProt']") as XmlElement;
        if (infNFe == null) return null;

        string Get(XmlNode? p, string name)
        {
            if (p == null) return "";
            var el = p.SelectSingleNode($"*[local-name()='{name}']");
            return el?.InnerText?.Trim() ?? "";
        }

        var ide = infNFe.SelectSingleNode("*[local-name()='ide']") as XmlElement;
        var emit = infNFe.SelectSingleNode("*[local-name()='emit']") as XmlElement;
        var enderEmit = emit?.SelectSingleNode("*[local-name()='enderEmit']") as XmlElement;
        var dest = infNFe.SelectSingleNode("*[local-name()='dest']") as XmlElement;
        var enderDest = dest?.SelectSingleNode("*[local-name()='enderDest']") as XmlElement;
        var total = infNFe.SelectSingleNode("*[local-name()='total']") as XmlElement;
        var icmsTot = total?.SelectSingleNode("*[local-name()='ICMSTot']") as XmlElement;
        var transp = infNFe.SelectSingleNode("*[local-name()='transp']") as XmlElement;
        var infAdic = infNFe.SelectSingleNode("*[local-name()='infAdic']") as XmlElement;

        var detList = infNFe.SelectNodes("*[local-name()='det']");
        var produtos = new List<DanfeProduto>();
        if (detList != null)
        {
            foreach (XmlNode det in detList)
            {
                var detEl = det as XmlElement;
                var prod = detEl?.SelectSingleNode("*[local-name()='prod']") as XmlElement;
                if (prod == null) continue;
                var imposto = detEl?.SelectSingleNode("*[local-name()='imposto']") as XmlElement;
                var icms = imposto?.SelectSingleNode("*[local-name()='ICMS']/*") as XmlElement;
                var orig = icms != null ? Get(icms, "orig") : "";
                var csosn = icms != null ? Get(icms, "CSOSN") : "";
                var cstIcms = icms != null ? Get(icms, "CST") : "";
                var origemCsosn = !string.IsNullOrEmpty(csosn)
                    ? $"{orig}/{csosn}"
                    : (!string.IsNullOrEmpty(cstIcms) ? $"{orig}/{cstIcms}" : orig);

                var ipi = imposto?.SelectSingleNode("*[local-name()='IPI']") as XmlElement;
                var ipiTrib = ipi?.SelectSingleNode("*[local-name()='IPITrib']") as XmlElement
                              ?? ipi?.SelectSingleNode("*[local-name()='IPINT']") as XmlElement;

                var ibscbs = imposto?.SelectSingleNode("*[local-name()='IBSCBS']") as XmlElement;
                var gIbscbs = ibscbs?.SelectSingleNode("*[local-name()='gIBSCBS']") as XmlElement;
                var gIbsUf = gIbscbs?.SelectSingleNode("*[local-name()='gIBSUF']") as XmlElement;
                var gIbsMun = gIbscbs?.SelectSingleNode("*[local-name()='gIBSMun']") as XmlElement;
                var gCbs = gIbscbs?.SelectSingleNode("*[local-name()='gCBS']") as XmlElement;

                var isNode = imposto?.SelectSingleNode("*[local-name()='IS']") as XmlElement;

                produtos.Add(new DanfeProduto
                {
                    CProd = Get(prod, "cProd"),
                    XProd = Get(prod, "xProd"),
                    Ncm = Get(prod, "NCM"),
                    Cfop = Get(prod, "CFOP"),
                    UCom = Get(prod, "uCom"),
                    QCom = Get(prod, "qCom"),
                    VUnCom = Get(prod, "vUnCom"),
                    VProd = Get(prod, "vProd"),
                    OrigemCsosn = origemCsosn,
                    VBcIcms = icms != null ? Get(icms, "vBC") : "",
                    VIcms = icms != null ? Get(icms, "vICMS") : "",
                    PIcms = icms != null ? Get(icms, "pICMS") : "",
                    VBcIpi = ipiTrib != null ? Get(ipiTrib, "vBC") : "",
                    VIpi = ipiTrib != null ? Get(ipiTrib, "vIPI") : "",
                    PIpi = ipiTrib != null ? Get(ipiTrib, "pIPI") : "",
                    CClassTrib = ibscbs != null ? Get(ibscbs, "cClassTrib") : "",
                    VBcIbsCbs = gIbscbs != null ? Get(gIbscbs, "vBC") : "",
                    PIbsUf = GetRtcAliq(gIbsUf, "pIBSUF"),
                    VIbsUf = gIbsUf != null ? Get(gIbsUf, "vIBSUF") : "",
                    PIbsMun = GetRtcAliq(gIbsMun, "pIBSMun"),
                    VIbsMun = gIbsMun != null ? Get(gIbsMun, "vIBSMun") : "",
                    PCbs = GetRtcAliq(gCbs, "pCBS"),
                    VCbs = gCbs != null ? Get(gCbs, "vCBS") : "",
                    VBcIs = isNode != null ? Get(isNode, "vBCIS") : "",
                    PIs = isNode != null ? Get(isNode, "pIS") : "",
                    VIs = isNode != null ? Get(isNode, "vIS") : ""
                });
            }
        }

        var tpNF = int.TryParse(Get(ide, "tpNF"), out var t) ? t : 1;
        var nNF = Get(ide, "nNF");
        var serie = Get(ide, "serie");
        var natOp = Get(ide, "natOp");
        var dhEmi = ParseDh(Get(ide, "dhEmi"));
        var dhSaiEnt = ParseDh(Get(ide, "dhSaiEnt"));
        var nProt = Get(infProt, "nProt");
        var dhRecbto = ParseDh(Get(infProt, "dhRecbto"));

        var emitCnpj = Get(emit, "CNPJ");
        var emitNome = Get(emit, "xNome");
        var emitIE = Get(emit, "IE");
        var emitCrt = Get(emit, "CRT");
        var emitLgr = Get(enderEmit, "xLgr");
        var emitNro = Get(enderEmit, "nro");
        var emitCpl = Get(enderEmit, "xCpl");
        var emitBairro = Get(enderEmit, "xBairro");
        var emitCep = Get(enderEmit, "CEP");
        var emitMun = Get(enderEmit, "xMun");
        var emitUf = Get(enderEmit, "UF");
        var emitFone = Get(enderEmit, "fone");

        var destCpfCnpj = Get(dest, "CPF");
        if (string.IsNullOrEmpty(destCpfCnpj)) destCpfCnpj = Get(dest, "CNPJ");
        var destNome = Get(dest, "xNome");
        var destLgr = Get(enderDest, "xLgr");
        var destNro = Get(enderDest, "nro");
        var destCpl = Get(enderDest, "xCpl");
        var destBairro = Get(enderDest, "xBairro");
        var destCep = Get(enderDest, "CEP");
        var destMun = Get(enderDest, "xMun");
        var destUf = Get(enderDest, "UF");
        var destFone = Get(enderDest, "fone");
        var destIE = Get(dest, "IE");

        var vBc = Get(icmsTot, "vBC");
        var vIcms = Get(icmsTot, "vICMS");
        var vBcst = Get(icmsTot, "vBCST");
        var vSt = Get(icmsTot, "vST");
        var vProd = Get(icmsTot, "vProd");
        var vFrete = Get(icmsTot, "vFrete");
        var vSeg = Get(icmsTot, "vSeg");
        var vDesc = Get(icmsTot, "vDesc");
        var vOutro = Get(icmsTot, "vOutro");
        var vIpi = Get(icmsTot, "vIPI");
        var vPis = Get(icmsTot, "vPIS");
        var vCofins = Get(icmsTot, "vCOFINS");
        var vNf = Get(icmsTot, "vNF");
        var vFcp = Get(icmsTot, "vFCP");
        var vFcpSt = Get(icmsTot, "vFCPST");
        var vIcmsUfDest = Get(icmsTot, "vICMSUFDest");
        var vFcpUfDest = Get(icmsTot, "vFCPUFDest");

        var ibscbsTot = total?.SelectSingleNode("*[local-name()='IBSCBSTot']") as XmlElement;
        var gIbsTot = ibscbsTot?.SelectSingleNode("*[local-name()='gIBS']") as XmlElement;
        var gIbsUfTot = gIbsTot?.SelectSingleNode("*[local-name()='gIBSUF']") as XmlElement;
        var gIbsMunTot = gIbsTot?.SelectSingleNode("*[local-name()='gIBSMun']") as XmlElement;
        var gCbsTot = ibscbsTot?.SelectSingleNode("*[local-name()='gCBS']") as XmlElement;
        var gMono = ibscbsTot?.SelectSingleNode("*[local-name()='gMono']") as XmlElement;
        var isTot = total?.SelectSingleNode("*[local-name()='ISTot']") as XmlElement;

        var vCbs = gCbsTot != null ? Get(gCbsTot, "vCBS") : "";
        var vIbsUf = gIbsUfTot != null ? Get(gIbsUfTot, "vIBSUF") : "";
        var vIbsMun = gIbsMunTot != null ? Get(gIbsMunTot, "vIBSMun") : "";
        var vIs = isTot != null ? Get(isTot, "vIS") : "";
        var vIbsMono = gMono != null ? Get(gMono, "vIBSMono") : "";
        var vCbsMono = gMono != null ? Get(gMono, "vCBSMono") : "";
        var vIbsMonoReten = gMono != null ? Get(gMono, "vIBSMonoReten") : "";
        var vCbsMonoReten = gMono != null ? Get(gMono, "vCBSMonoReten") : "";

        var modFrete = Get(transp, "modFrete");
        var transporta = transp?.SelectSingleNode("*[local-name()='transporta']") as XmlElement;
        var veiculo = transp?.SelectSingleNode("*[local-name()='veiculo']") as XmlElement;
        var vol = transp?.SelectSingleNode("*[local-name()='vol']") as XmlElement;
        var transpNome = transporta != null ? Get(transporta, "xNome") : "";
        var transpCnpj = transporta != null ? Get(transporta, "CNPJ") : "";
        var transpCpf = transporta != null ? Get(transporta, "CPF") : "";
        var transpCnpjCpf = !string.IsNullOrEmpty(transpCnpj) ? FormatCnpj(transpCnpj) : (!string.IsNullOrEmpty(transpCpf) ? FormatCpfCnpj(transpCpf) : "");
        var transpEndereco = transporta != null ? Get(transporta, "xEnder") : "";
        var transpMunicipio = transporta != null ? Get(transporta, "xMun") : "";
        var transpUf = transporta != null ? Get(transporta, "UF") : "";
        var transpIE = transporta != null ? Get(transporta, "IE") : "";
        var transpCodAntt = transp != null ? Get(transp, "cAntt") : ""; if (string.IsNullOrEmpty(transpCodAntt) && transporta != null) transpCodAntt = Get(transporta, "ANTT");
        var transpPlaca = veiculo != null ? Get(veiculo, "placa") : "";
        var transpPlacaUf = veiculo != null ? Get(veiculo, "UF") : "";
        var volQty = vol != null ? Get(vol, "qVol") : "";
        var volEsp = vol != null ? Get(vol, "esp") : "";
        var volMarca = vol != null ? Get(vol, "marca") : "";
        var volNumero = vol != null ? Get(vol, "nVol") : "";
        var pesoB = vol != null ? Get(vol, "pesoB") : "";
        var pesoL = vol != null ? Get(vol, "pesoL") : "";
        var modFreteDesc = modFrete == "0" ? "(0) Emitente" : modFrete == "1" ? "(1) Destinatário" : "(9) Sem frete";
        var transpVolLine = string.IsNullOrEmpty(volQty) && string.IsNullOrEmpty(volEsp) ? "" : $"{volQty ?? ""} {volEsp ?? ""} {pesoB ?? ""} {pesoL ?? ""}".Trim();

        var emitEndereco = $"{emitLgr}, {emitNro}".TrimEnd(' ', ',');
        if (!string.IsNullOrEmpty(emitCpl)) emitEndereco += " " + emitCpl;
        var emitBairroCep = $"{emitBairro} - CEP {FormatCep(emitCep)}";
        var emitMunicipioUfFone = $"{emitMun}/{emitUf} Telefones: {emitFone}".TrimEnd(' ', '/', ':');

        var destEndereco = $"{destLgr}, {destNro}".TrimEnd(' ', ',');
        if (!string.IsNullOrEmpty(destCpl)) destEndereco += " " + destCpl;

        var infAdicText = Get(infAdic, "infCpl");
        if (string.IsNullOrEmpty(infAdicText)) infAdicText = Get(infAdic, "infAdFisco");

        return new DanfeData
        {
            TpNF = tpNF,
            NNF = nNF,
            Serie = serie,
            NatOp = natOp,
            DhEmi = dhEmi,
            DhSaiEnt = dhSaiEnt,
            NProt = nProt,
            DhRecbto = dhRecbto,
            EmitenteCnpj = emitCnpj,
            EmitenteRazaoSocial = emitNome,
            EmitenteIE = emitIE,
            EmitenteEndereco = emitEndereco,
            EmitenteBairroCep = emitBairroCep,
            EmitenteMunicipioUfFone = emitMunicipioUfFone,
            Crt = emitCrt,
            TipoRegimeApuracaoIbsCbs = "",
            DestCpfCnpj = FormatCpfCnpj(destCpfCnpj),
            DestNome = destNome,
            DestEndereco = destEndereco,
            DestBairro = destBairro,
            DestCep = FormatCep(destCep),
            DestMunicipio = destMun,
            DestUf = destUf,
            DestFone = destFone,
            DestIE = destIE,
            VBc = vBc,
            VIcms = vIcms,
            VBcst = vBcst,
            VSt = vSt,
            VProd = vProd,
            VFrete = vFrete,
            VSeg = vSeg,
            VDesc = vDesc,
            VOutro = vOutro,
            VIpi = vIpi,
            VPis = vPis,
            VCofins = vCofins,
            VNf = vNf,
            VFcp = vFcp,
            VFcpSt = vFcpSt,
            VIcmsUfDest = vIcmsUfDest,
            VFcpUfDest = vFcpUfDest,
            VCbs = vCbs,
            VIbsUf = vIbsUf,
            VIbsMun = vIbsMun,
            VIs = vIs,
            VIbsMono = vIbsMono,
            VCbsMono = vCbsMono,
            VIbsMonoReten = vIbsMonoReten,
            VCbsMonoReten = vCbsMonoReten,
            TranspModFreteDesc = modFreteDesc,
            TranspNome = transpNome,
            TranspCnpjCpf = transpCnpjCpf,
            TranspEndereco = transpEndereco,
            TranspMunicipio = transpMunicipio,
            TranspUf = transpUf,
            TranspIE = transpIE,
            TranspCodAntt = transpCodAntt,
            TranspPlaca = transpPlaca,
            TranspPlacaUf = transpPlacaUf,
            VolQty = volQty,
            VolEsp = volEsp,
            VolMarca = volMarca,
            VolNumero = volNumero,
            VolPesoB = pesoB,
            VolPesoL = pesoL,
            TranspVolLine = transpVolLine,
            Produtos = produtos,
            InfAdic = infAdicText
        };
    }

    private static string ParseDh(string dh)
    {
        if (string.IsNullOrEmpty(dh)) return "";
        if (DateTime.TryParse(dh, Inv, System.Globalization.DateTimeStyles.None, out var dt))
            return dt.ToString("dd/MM/yyyy HH:mm:ss", Inv);
        return dh;
    }

    private static string DateFromDh(string dh)
    {
        if (string.IsNullOrEmpty(dh)) return "";
        var i = dh.IndexOf(' ');
        return i > 0 ? dh.Substring(0, i) : dh;
    }

    private static string TimeFromDh(string dh)
    {
        if (string.IsNullOrEmpty(dh)) return "";
        var i = dh.IndexOf(' ');
        return i >= 0 && i + 1 < dh.Length ? dh.Substring(i + 1) : "";
    }

    private static string FormatCnpj(string cnpj)
    {
        var d = NfeChaveHelper.CleanDigits(cnpj);
        if (d.Length != 14) return cnpj;
        return $"{d.Substring(0, 2)}.{d.Substring(2, 3)}.{d.Substring(5, 3)}/{d.Substring(8, 4)}-{d.Substring(12, 2)}";
    }

    private static string FormatCpfCnpj(string doc)
    {
        var d = NfeChaveHelper.CleanDigits(doc);
        if (d.Length == 11) return $"{d.Substring(0, 3)}.{d.Substring(3, 3)}.{d.Substring(6, 3)}-{d.Substring(9, 2)}";
        if (d.Length == 14) return FormatCnpj(doc);
        return doc;
    }

    private static string FormatCep(string cep)
    {
        var d = NfeChaveHelper.CleanDigits(cep);
        if (d.Length != 8) return cep;
        return $"{d.Substring(0, 5)}-{d.Substring(5, 3)}";
    }

    private static readonly CultureInfo PtBr = new("pt-BR");

    /// <summary>Formata valor numérico para pt-BR (vírgula decimal). Ex.: "12.40" -> "12,40".</summary>
    private static string FormatDecimalPtBr(string? value, int decimals = 2)
    {
        if (string.IsNullOrWhiteSpace(value)) return value ?? "";
        var normalized = value.Trim().Replace(',', '.');
        if (decimal.TryParse(normalized, System.Globalization.NumberStyles.Number, Inv, out var num))
            return num.ToString($"N{decimals}", PtBr);
        return value;
    }

    private static string FormatNfeNumberForCanhoto(string nNF)
    {
        var d = (nNF ?? "").Trim();
        if (string.IsNullOrEmpty(d) || !int.TryParse(d, System.Globalization.NumberStyles.None, Inv, out var num))
            return nNF ?? "";
        var s = num.ToString("D9", Inv);
        return $"{s.Substring(0, 3)}.{s.Substring(3, 3)}.{s.Substring(6, 3)}";
    }

    private static string FormatChaveForDisplay(string chave)
    {
        if (string.IsNullOrEmpty(chave) || chave.Length != 44) return chave;
        var sb = new StringBuilder();
        for (int i = 0; i < 44; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(chave[i]);
        }
        return sb.ToString();
    }

    /// <summary>Gera código de barras Code 128 da chave (44 dígitos) em PNG. Retorna null se chave inválida ou erro.</summary>
    private static byte[]? TryGetChaveBarcodePng(string chave)
    {
        if (string.IsNullOrEmpty(chave)) return null;
        var digits = new string(chave.Where(char.IsDigit).ToArray());
        if (digits.Length != 44) return null;
        try
        {
            var writer = new BarcodeWriter<Rgba32>
            {
                Format = ZXing.BarcodeFormat.CODE_128,
                Options = new EncodingOptions
                {
                    Width = 320,
                    Height = 50,
                    Margin = 2,
                    PureBarcode = false
                }
            };
            using var image = writer.Write(digits);
            using var ms = new MemoryStream();
            image.SaveAsPng(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private sealed class DanfeData
    {
        public int TpNF { get; set; }
        public string NNF { get; set; } = "";
        public string Serie { get; set; } = "";
        public string NatOp { get; set; } = "";
        public string DhEmi { get; set; } = "";
        public string DhSaiEnt { get; set; } = "";
        public string NProt { get; set; } = "";
        public string DhRecbto { get; set; } = "";
        public string EmitenteCnpj { get; set; } = "";
        public string EmitenteRazaoSocial { get; set; } = "";
        public string EmitenteIE { get; set; } = "";
        public string EmitenteEndereco { get; set; } = "";
        public string EmitenteBairroCep { get; set; } = "";
        public string EmitenteMunicipioUfFone { get; set; } = "";
        public string Crt { get; set; } = "";
        /// <summary>Reservado pela NT 2026.010 até publicação da tag/ID.</summary>
        public string TipoRegimeApuracaoIbsCbs { get; set; } = "";
        public string DestCpfCnpj { get; set; } = "";
        public string DestNome { get; set; } = "";
        public string DestEndereco { get; set; } = "";
        public string DestBairro { get; set; } = "";
        public string DestCep { get; set; } = "";
        public string DestMunicipio { get; set; } = "";
        public string DestUf { get; set; } = "";
        public string DestFone { get; set; } = "";
        public string DestIE { get; set; } = "";
        public string VBc { get; set; } = "";
        public string VIcms { get; set; } = "";
        public string VBcst { get; set; } = "";
        public string VSt { get; set; } = "";
        public string VProd { get; set; } = "";
        public string VFrete { get; set; } = "";
        public string VSeg { get; set; } = "";
        public string VDesc { get; set; } = "";
        public string VOutro { get; set; } = "";
        public string VIpi { get; set; } = "";
        public string VPis { get; set; } = "";
        public string VCofins { get; set; } = "";
        public string VNf { get; set; } = "";
        public string VFcp { get; set; } = "";
        public string VFcpSt { get; set; } = "";
        public string VIcmsUfDest { get; set; } = "";
        public string VFcpUfDest { get; set; } = "";
        public string VCbs { get; set; } = "";
        public string VIbsUf { get; set; } = "";
        public string VIbsMun { get; set; } = "";
        public string VIs { get; set; } = "";
        public string VIbsMono { get; set; } = "";
        public string VCbsMono { get; set; } = "";
        public string VIbsMonoReten { get; set; } = "";
        public string VCbsMonoReten { get; set; } = "";
        public string TranspModFreteDesc { get; set; } = "";
        public string TranspNome { get; set; } = "";
        public string TranspCnpjCpf { get; set; } = "";
        public string TranspEndereco { get; set; } = "";
        public string TranspMunicipio { get; set; } = "";
        public string TranspUf { get; set; } = "";
        public string TranspIE { get; set; } = "";
        public string TranspCodAntt { get; set; } = "";
        public string TranspPlaca { get; set; } = "";
        public string TranspPlacaUf { get; set; } = "";
        public string VolQty { get; set; } = "";
        public string VolEsp { get; set; } = "";
        public string VolMarca { get; set; } = "";
        public string VolNumero { get; set; } = "";
        public string VolPesoB { get; set; } = "";
        public string VolPesoL { get; set; } = "";
        public string TranspVolLine { get; set; } = "";
        public List<DanfeProduto> Produtos { get; set; } = new();
        public string InfAdic { get; set; } = "";
    }

    private sealed class DanfeProduto
    {
        public string CProd { get; set; } = "";
        public string XProd { get; set; } = "";
        public string Ncm { get; set; } = "";
        public string Cfop { get; set; } = "";
        public string UCom { get; set; } = "";
        public string QCom { get; set; } = "";
        public string VUnCom { get; set; } = "";
        public string VProd { get; set; } = "";
        public string OrigemCsosn { get; set; } = "";
        public string VBcIcms { get; set; } = "";
        public string VIcms { get; set; } = "";
        public string VBcIpi { get; set; } = "";
        public string VIpi { get; set; } = "";
        public string PIcms { get; set; } = "";
        public string PIpi { get; set; } = "";
        public string CClassTrib { get; set; } = "";
        public string VBcIbsCbs { get; set; } = "";
        public string PIbsUf { get; set; } = "";
        public string VIbsUf { get; set; } = "";
        public string PIbsMun { get; set; } = "";
        public string VIbsMun { get; set; } = "";
        public string PCbs { get; set; } = "";
        public string VCbs { get; set; } = "";
        public string VBcIs { get; set; } = "";
        public string PIs { get; set; } = "";
        public string VIs { get; set; } = "";
    }
}
