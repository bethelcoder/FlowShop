using System.Net;
using System.Text;
using Flowshop.Modules.Catalog.Application.Import;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.BuildingBlocks.Net;

namespace Flowshop.UnitTests.Catalog;

public class ProductCsvTests
{
    // Shaped like a Shopify product export: one product per Handle, extra rows add variants and photos.
    private const string ShopifyFile = """
        Handle,Title,Body (HTML),Vendor,Type,Tags,Published,Option1 Name,Option1 Value,Option2 Name,Option2 Value,Variant SKU,Variant Inventory Tracker,Variant Inventory Qty,Variant Price,Variant Compare At Price,Image Src,Image Position,Image Alt Text,Gift Card,SEO Title,SEO Description,Status
        wrap-dress,Shweshwe Wrap Dress,"<p>Hand-made in Durban.</p><ul><li>100% cotton</li><li>Wash cold, ""gently""</li></ul>",Thandi,Dresses,,TRUE,Size,S,Colour,Blue,WD-S-B,shopify,3,899.00,1099.00,https://cdn.example.com/dress-front.jpg,1,Front view,FALSE,Wrap dress,"Shweshwe, made to order",active
        wrap-dress,,,,,,,,M,,Blue,WD-M-B,shopify,0,899.00,1099.00,https://cdn.example.com/dress-back.jpg,2,,,,,
        wrap-dress,,,,,,,,S,,Red,WD-S-R,shopify,5,949.00,,,,,,,,
        lip-balm,Rooibos Lip Balm,<p>Soft &amp; soothing</p>,,Beauty,,FALSE,Title,Default Title,,,LB-1,,,45,,https://cdn.example.com/balm.png,1,,FALSE,,,draft
        voucher,Gift voucher,,,,,TRUE,Title,Default Title,,,,,,100,,,,,TRUE,,,active
        """;

    // Shaped like a WooCommerce product export: variations point at their parent with "id:<ID>".
    private const string WooFile = """
        ID,Type,SKU,Name,Published,Short description,Description,In stock?,Stock,Sale price,Regular price,Categories,Images,Parent,Attribute 1 name,Attribute 1 value(s),Attribute 2 name,Attribute 2 value(s)
        10,simple,KR-1,Beaded Key Ring,1,Bright beads,,1,12,,"85,00","Accessories > Key rings, Uncategorized",https://shop.example.com/kr.jpg,,,,,
        11,variable,TS,Township T-shirt,1,,<p>Organic cotton</p>,1,,,,Clothing,"https://shop.example.com/ts1.jpg, https://shop.example.com/ts2.jpg",,Size,"S, M",Colour,"White, Black"
        12,variation,TS-S-W,Township T-shirt - S White,1,,,1,4,250,300,,,id:11,Size,S,Colour,White
        13,variation,TS-M-B,Township T-shirt - M Black,1,,,0,,,300,,https://shop.example.com/ts-black.jpg,id:11,Size,M,Colour,Black
        14,variation,TS-ANY,Township T-shirt - any,1,,,1,,,300,,,id:11,Size,,Colour,White
        15,grouped,,Gift set,1,,,1,,,,,,,,,,
        16,simple,KR-2,Beaded Key Ring,0,,,1,,,90,,,,,,,
        """;

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n"));

    [Fact]
    public void Reads_a_shopify_export()
    {
        var catalog = ProductCsv.Read(Bytes(ShopifyFile));
        Assert.Equal(ProductCsv.Shopify, catalog.Format);
        Assert.Equal(2, catalog.Products.Count);

        var dress = catalog.Products[0];
        Assert.Equal("wrap-dress", dress.Handle);
        Assert.Equal(ProductStatus.Active, dress.Status);
        Assert.Equal("Hand-made in Durban.\n\n• 100% cotton\n• Wash cold, \"gently\"", dress.Description);
        Assert.Equal(["Size", "Colour"], dress.Options.Select(o => o.Name));
        Assert.Equal(["S", "M"], dress.Options[0].Values);
        Assert.Equal(["Blue", "Red"], dress.Options[1].Values);
        Assert.Equal(3, dress.Variants.Count);
        Assert.Equal(89_900, dress.Variants[0].PriceCents);
        Assert.Equal(109_900, dress.Variants[0].CompareAtPriceCents);
        Assert.True(dress.Variants[1].TrackInventory);
        Assert.Equal(0, dress.Variants[1].InventoryQuantity);
        Assert.Equal(["https://cdn.example.com/dress-front.jpg", "https://cdn.example.com/dress-back.jpg"], dress.Images.Select(i => i.Url));
        Assert.Equal("Front view", dress.Images[0].Alt);
        Assert.Equal(["Dresses"], dress.Collections);
        Assert.Equal("Shweshwe, made to order", dress.SeoDescription);

        var balm = catalog.Products[1];
        Assert.Equal(ProductStatus.Draft, balm.Status);
        Assert.Empty(balm.Options);
        var variant = Assert.Single(balm.Variants);
        Assert.Null(variant.Option1);
        Assert.False(variant.TrackInventory);
        Assert.Equal("Soft & soothing", balm.Description);

        Assert.Contains(catalog.Warnings, w => w.Product == "Gift voucher" && w.Message.Contains("gift cards"));
    }

    [Fact]
    public void Reads_a_woocommerce_export()
    {
        var catalog = ProductCsv.Read(Bytes(WooFile));
        Assert.Equal(ProductCsv.WooCommerce, catalog.Format);
        Assert.Equal(3, catalog.Products.Count);

        var keyRing = catalog.Products[0];
        Assert.Null(keyRing.Handle);
        Assert.Equal(8_500, Assert.Single(keyRing.Variants).PriceCents); // "85,00"
        Assert.True(keyRing.Variants[0].TrackInventory);
        Assert.Equal(12, keyRing.Variants[0].InventoryQuantity);
        Assert.Equal(["Key rings"], keyRing.Collections); // last level only, "Uncategorized" dropped
        Assert.Equal("Bright beads", keyRing.Description); // short description when there's no long one

        var shirt = catalog.Products[1];
        Assert.Equal(["Size", "Colour"], shirt.Options.Select(o => o.Name));
        Assert.Equal(2, shirt.Variants.Count);
        Assert.Equal(25_000, shirt.Variants[0].PriceCents); // on sale
        Assert.Equal(30_000, shirt.Variants[0].CompareAtPriceCents);
        Assert.True(shirt.Variants[1].TrackInventory); // "In stock?" 0 → sold out
        Assert.Equal(0, shirt.Variants[1].InventoryQuantity);
        Assert.Equal(3, shirt.Images.Count); // parent's two + the variation's
        Assert.Equal("Organic cotton", shirt.Description);

        Assert.Equal(ProductStatus.Draft, catalog.Products[2].Status);
        Assert.Contains(catalog.Warnings, w => w.Message.Contains("'any'"));
        Assert.Contains(catalog.Warnings, w => w.Product == "Gift set" && w.Message.Contains("grouped"));
    }

    [Fact]
    public void Rejects_files_it_does_not_recognise()
    {
        var error = Assert.Throws<FormatException>(() => ProductCsv.Read(Bytes("Name,Price\nShoe,100")));
        Assert.Contains("Shopify", error.Message);
    }

    [Fact]
    public void Handles_quotes_newlines_and_a_byte_order_mark()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("a,b\r\n\"x, \"\"y\"\"\nz\",2\r\n\r\n")).ToArray();
        var rows = Csv.Parse(Csv.Decode(bytes), 10);
        Assert.Equal(2, rows.Count);
        Assert.Equal("a", rows[0][0]); // BOM removed
        Assert.Equal("x, \"y\"\nz", rows[1][0]);
        Assert.Equal("2", rows[1][1]);
    }

    [Fact]
    public void Falls_back_to_windows_1252_for_old_excel_files()
    {
        var latin = Encoding.Latin1.GetBytes("Handle,Title\ncafe,Café crème");
        Assert.Contains("Café", Csv.Decode(latin));
    }

    [Fact]
    public void Refuses_huge_files() =>
        Assert.Throws<CsvTooLargeException>(() => Csv.Parse(string.Join("\n", Enumerable.Repeat("a,b", 50)), 10));

    [Theory]
    [InlineData("199.00", 19_900L)]
    [InlineData("199,99", 19_999L)]
    [InlineData("R 1 299.50", 129_950L)]
    [InlineData("1,299.50", 129_950L)]
    [InlineData("", null)]
    [InlineData("free", null)]
    [InlineData("-5", null)]
    public void Reads_prices(string text, long? cents) => Assert.Equal(cents, ProductCsv.Cents(text));

    [Fact]
    public void Turns_html_into_plain_text() =>
        Assert.Equal("Line one\nLine two\n\nNext", ProductCsv.HtmlToText("<script>alert(1)</script><p>Line one<br>Line   two</p><p></p><p></p><div>Next</div>"));

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("41.0.0.1", true)]
    [InlineData("2c0f:fb50::1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.5", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)] // cloud metadata
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("64:ff9b::a9fe:a9fe", false)] // NAT64 of 169.254.169.254
    public void Only_public_addresses_may_be_fetched(string address, bool allowed) =>
        Assert.Equal(allowed, PublicOnlyHttp.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("450", 1, 450)]
    [InlineData("0,75", 1000, 750)]
    [InlineData("1.2", 1000, 1200)]
    [InlineData("0", 1, null)]
    [InlineData("", 1000, null)]
    [InlineData("heavy", 1000, null)]
    [InlineData("5000", 1000, null)] // 5 tonnes: not a parcel
    public void Reads_weights(string text, int gramsPerUnit, int? grams) => Assert.Equal(grams, ProductCsv.Grams(text, gramsPerUnit));

    [Fact]
    public void Imports_the_heaviest_variant_weight()
    {
        const string shopify = """
            Handle,Title,Option1 Name,Option1 Value,Variant Price,Variant Grams
            mug,Clay Mug,Size,Small,120.00,350
            mug,,,Large,150.00,520
            """;
        Assert.Equal(520, Assert.Single(ProductCsv.Read(Encoding.UTF8.GetBytes(shopify)).Products).WeightGrams);

        const string woo = """
            ID,Type,SKU,Name,Published,Regular price,Weight (kg)
            1,simple,M-1,Clay Mug,1,120,"0,35"
            """;
        Assert.Equal(350, Assert.Single(ProductCsv.Read(Encoding.UTF8.GetBytes(woo)).Products).WeightGrams);
    }
}
