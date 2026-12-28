using HCP.Domain;
using HCP.Domain.Constants;
using HCP.Domain.Entities.Business;
using HCP.Domain.Enums;
using HCP.Infrastructure.HanoiCheck;
using HCP.Infrastructure.Persistence;
using HCP.Infrastructure.Services;
using HCP.Infrastructure.Services.BanHang;
using HCP.Infrastructure.Services.MaTuSinh;
using HCP.Infrastructure.Services.ThongBao;
using Microsoft.EntityFrameworkCore;

namespace HCP.Tests;

/// <summary>Fake không gọi mạng - các test ở đây chỉ dùng đơn nguồn nội bộ nên không bao giờ được gọi thật;
/// đơn nguồn HanoiCheck có test riêng ở <see cref="DonHangBanServiceHnCTests"/>.</summary>
public sealed class FakeHanoiCheckOrderCommandClient : IHanoiCheckOrderCommandClient
{
    public Func<string, ProcessOrderRequest, OrderCommandResult>? XuLyDon;
    public Func<string, string, OrderCommandResult>? DoiTrangThai;

    /// <summary>Thông tin lần giao của lần gọi DA_GIAO gần nhất - để test A5 kiểm chứng chi_tiet + ảnh giao hàng.</summary>
    public GiaoHangInput? GiaoHangCuoi;

    /// <summary>Nội dung lần gọi "process" gần nhất - để kiểm người giao / nguồn hàng đã gửi những gì.</summary>
    public ProcessOrderRequest? XuLyDonCuoi;

    public Task<OrderCommandResult> XuLyDonAsync(string tenantId, string maDon, ProcessOrderRequest noiDung,
                                                 CancellationToken ct = default)
    {
        XuLyDonCuoi = noiDung;
        return Task.FromResult(XuLyDon?.Invoke(maDon, noiDung) ?? OrderCommandResult.ChuaCauHinhKq("stub"));
    }

    public Task<OrderCommandResult> DoiTrangThaiAsync(string tenantId, string maDon, string trangThai, string? ghiChu,
                                                      CancellationToken ct = default, GiaoHangInput? giaoHang = null)
    {
        if (giaoHang is not null) GiaoHangCuoi = giaoHang;
        return Task.FromResult(DoiTrangThai?.Invoke(maDon, trangThai) ?? OrderCommandResult.ChuaCauHinhKq("stub"));
    }
}

/// <summary>Fake không gọi Firebase - chỉ ghi lại lệnh gọi để test kiểm nội dung nếu cần.</summary>
public sealed class FakePushNotificationService : IPushNotificationService
{
    public sealed record LanGui(string TenantId, IReadOnlyList<string> VaiTro, string TieuDe, string NoiDung,
                                IReadOnlyDictionary<string, string>? DuLieu);

    public readonly List<LanGui> DaGui = new();

    public Task GuiTheoQuyenAsync(string tenantId, IReadOnlyList<string> vaiTro, string tieuDe, string noiDung,
                                  IReadOnlyDictionary<string, string>? duLieu = null, CancellationToken ct = default)
    {
        DaGui.Add(new LanGui(tenantId, vaiTro, tieuDe, noiDung, duLieu));
        return Task.CompletedTask;
    }
}

/// <summary>
/// Kiểm chứng đơn hàng bán: lập đơn (mã tự sinh, tổng tiền), vòng đời trạng thái, xuất kho trừ tồn theo lô
/// (gợi ý FEFO cộng dồn các dòng, cho người dùng đổi lô), chặn phân bổ sai, huỷ khi đang giao trả hàng về lô.
/// </summary>
public class DonHangBanServiceTests
{
    private const string CoSo = "coso-a";
    private readonly string _dbName = Guid.NewGuid().ToString();

    private AppDbContext MoDb()
    {
        var accessor = new TestMultiTenantContextAccessor();
        accessor.SetTenant(CoSo);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(_dbName).Options;
        return new AppDbContext(accessor, options);
    }

    private static DonHangBanService Svc(AppDbContext db) =>
        new(db, new MaTuSinhService(db), new FakeHanoiCheckOrderCommandClient(), new FakePushNotificationService());

    /// <summary>Xác nhận đã giao bắt buộc có ảnh chứng minh.</summary>
    internal static readonly IReadOnlyList<AnhDauVao> AnhGiaoMau =
        new[] { new AnhDauVao("giao.jpg", "/uploads/coso-a/2026/09/giao.jpg") };

    /// <summary>
    /// BANH_MI tồn 2 lô: LOTP_A 5 (hết hạn trước), LOTP_B 10. Hạn dùng tính TƯƠNG ĐỐI theo hôm nay vì
    /// xuất kho nay chặn lô đã hết hạn - để ngày cố định thì test tự hỏng khi ngày đó trôi qua.
    /// </summary>
    private void Seed()
    {
        using var db = MoDb();
        db.Products.Add(new Product { MaSanPham = "BANH_MI", TenSanPham = "Bánh mì", MaLoaiSp = "x",
                                      LoaiSanPham = LoaiSanPham.ThanhPham, DonViTinh = "cái" });
        db.Products.Add(new Product { MaSanPham = "BOT_MI", TenSanPham = "Bột mì", LoaiSanPham = LoaiSanPham.NguyenLieu });
        db.Warehouses.Add(new Warehouse { MaKho = "KHO01", TenKho = "Kho", DiaChi = "HN" });
        db.KhachHangs.Add(new KhachHang { MaKhachHang = "KH01", TenKhachHang = "Cửa hàng A", DiaChi = "12 Láng Hạ" });
        db.Staff.Add(new Staff { MaNhanSu = "NS01", HoTen = "Người giao" });
        foreach (var (lo, sl, hsd) in new[]
                 { ("LOTP_B", 10m, GioVietNam.HomNay.AddDays(20)), ("LOTP_A", 5m, GioVietNam.HomNay.AddDays(10)) })
        {
            db.KhoGiaoDichs.Add(new KhoGiaoDich
            {
                MaSanPham = "BANH_MI", MaKho = "KHO01", MaLo = lo, SoLuong = sl, HanSuDung = hsd,
                Loai = LoaiGiaoDichKho.NhapThanhPham, ThoiGianUtc = DateTime.UtcNow
            });
        }
        db.SaveChanges();
    }

    private decimal TonLo(string lo)
    {
        using var db = MoDb();
        return db.KhoGiaoDichs.Where(g => g.MaSanPham == "BANH_MI" && g.MaLo == lo).Sum(g => (decimal?)g.SoLuong) ?? 0m;
    }

    private static DonHangBan Don(params (decimal SoLuong, decimal DonGia)[] dong) => new()
    {
        MaKhachHang = "KH01", MaKho = "KHO01", NgayDat = new DateOnly(2026, 9, 13),
        Dong = dong.Select(d => new DonHangBanDong { MaThanhPham = "BANH_MI", SoLuong = d.SoLuong, DonGia = d.DonGia }).ToList()
    };

    private async Task<int> TaoAsync(DonHangBan don)
    {
        using var db = MoDb();
        var kq = await Svc(db).TaoAsync(don);
        Assert.True(kq.ThanhCong, kq.ThongBao);
        return don.Id;
    }

    private async Task<KetQuaThaoTac> ChayAsync(Func<DonHangBanService, Task<KetQuaThaoTac>> f)
    {
        using var db = MoDb();
        return await f(Svc(db));
    }

    // ===== Chặn xuất bán hàng quá hạn =====

    /// <summary>Thêm một lô ĐÃ HẾT HẠN của BANH_MI vào kho, trả về mã lô.</summary>
    private string NhapLoHetHan(decimal soLuong = 50m)
    {
        using var db = MoDb();
        db.KhoGiaoDichs.Add(new KhoGiaoDich
        {
            MaSanPham = "BANH_MI", MaKho = "KHO01", MaLo = "LOTP_HET_HAN", SoLuong = soLuong,
            HanSuDung = GioVietNam.HomNay.AddDays(-3),
            Loai = LoaiGiaoDichKho.NhapThanhPham, ThoiGianUtc = DateTime.UtcNow
        });
        db.SaveChanges();
        return "LOTP_HET_HAN";
    }

    /// <summary>
    /// Lô quá hạn có hạn dùng sớm nhất nên trước đây FEFO luôn đẩy nó lên đầu VÀ điền sẵn số lượng - đúng cái
    /// bẫy làm người dùng xuất nhầm hàng hết hạn. Nay nó phải xuống cuối và không được gợi ý.
    /// </summary>
    [Fact]
    public async Task Goi_Y_Khong_Chon_San_Lo_Da_Het_Han_Va_Day_Xuong_Cuoi()
    {
        Seed();
        var loHet = NhapLoHetHan();
        var id = await TaoAsync(Don((4, 5000)));

        using var db = MoDb();
        var goiY = await Svc(db).GoiYXuatKhoAsync(id);
        var lo = Assert.Single(goiY).Lo;

        Assert.Equal(loHet, lo[^1].MaLo);                                  // xuống cuối danh sách
        Assert.Equal(0m, lo.Single(l => l.MaLo == loHet).GoiY);            // không điền sẵn
        Assert.Equal(4m, lo.Where(l => l.MaLo != loHet).Sum(l => l.GoiY)); // vẫn gợi ý đủ từ lô còn hạn
        Assert.Equal("LOTP_A", lo[0].MaLo);                                // FEFO trong nhóm còn hạn giữ nguyên
    }

    /// <summary>Chặn ở SERVER chứ không chỉ ẩn trên giao diện - app bản cũ gửi thẳng lô hết hạn cũng bị chặn.</summary>
    [Fact]
    public async Task Xuat_Kho_Chan_Lo_Da_Het_Han_Du_Nguoi_Dung_Co_Chon()
    {
        Seed();
        var loHet = NhapLoHetHan();
        var id = await TaoAsync(Don((4, 5000)));
        int dongId;
        using (var db = MoDb()) dongId = (await db.DonHangBanDongs.SingleAsync()).Id;

        var kq = await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(dongId, loHet, 4m, null) }, "NS01"));

        Assert.False(kq.ThanhCong, kq.ThongBao);
        Assert.Contains("hết hạn", kq.ThongBao);
        Assert.Equal(50m, TonLo(loHet));   // không trừ tồn
        using var db2 = MoDb();
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, (await db2.DonHangBans.SingleAsync()).TrangThai);
    }

    /// <summary>Lô còn hạn thì xuất bình thường - chốt chặn không làm hỏng luồng thường.</summary>
    [Fact]
    public async Task Xuat_Kho_Lo_Con_Han_Van_Binh_Thuong_Khi_Kho_Co_Lo_Het_Han()
    {
        Seed();
        NhapLoHetHan();
        var id = await TaoAsync(Don((4, 5000)));

        Assert.True((await ChayAsync(s => s.XuatKhoAsync(id, null, "NS01"))).ThanhCong);
        Assert.Equal(1m, TonLo("LOTP_A"));            // 5 - 4, lấy từ lô còn hạn sớm nhất
        Assert.Equal(50m, TonLo("LOTP_HET_HAN"));     // lô hết hạn không bị đụng tới
    }

    /// <summary>
    /// Đơn "nhập bù" cho ngày giao đã qua: lô còn hạn TẠI ngày giao nhưng nay đã quá HSD vẫn phải xuất
    /// được - chốt xét theo min(hôm nay, ngày giao), không cứng theo hôm nay. Ngày giao quá khứ chỉ có ở
    /// đơn HanoiCheck (lập tay bị chặn) nên gán thẳng NgayGiao sau khi tạo để mô phỏng.
    /// </summary>
    [Fact]
    public async Task Xuat_Kho_Don_Nhap_Bu_Cho_Phep_Lo_Con_Han_Luc_Giao()
    {
        Seed();
        using (var db = MoDb())   // lô nay đã quá HSD (hôm qua) nhưng còn hạn vào ngày giao (3 ngày trước)
        {
            db.KhoGiaoDichs.Add(new KhoGiaoDich
            {
                MaSanPham = "BANH_MI", MaKho = "KHO01", MaLo = "LO_BU", SoLuong = 20m,
                HanSuDung = GioVietNam.HomNay.AddDays(-1),
                Loai = LoaiGiaoDichKho.NhapThanhPham, ThoiGianUtc = DateTime.UtcNow
            });
            db.SaveChanges();
        }
        var id = await TaoAsync(Don((4, 5000)));
        int dongId;
        using (var db = MoDb())
        {
            var don = await db.DonHangBans.Include(d => d.Dong).SingleAsync();
            don.NgayGiao = GioVietNam.HomNay.AddDays(-3);   // nhập bù cho ngày đã qua
            await db.SaveChangesAsync();
            dongId = don.Dong.Single().Id;
        }

        var kq = await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(dongId, "LO_BU", 4m, null) }, "NS01"));

        Assert.True(kq.ThanhCong, kq.ThongBao);
        Assert.Equal(16m, TonLo("LO_BU"));   // 20 - 4: lô còn hạn lúc giao vẫn trừ được
    }

    [Fact]
    public async Task Tao_Don_Tu_Sinh_Ma_Tinh_Tong_Tien_Lay_Dia_Chi_Khach_Chua_Dong_Kho()
    {
        Seed();
        var id = await TaoAsync(Don((3, 5000), (2, 4000)));
        var id2 = await TaoAsync(Don((1, 5000)));

        using var db = MoDb();
        var don = await db.DonHangBans.Include(d => d.Dong).SingleAsync(d => d.Id == id);
        Assert.Equal("DH-20260913-001", don.MaDonHang);
        Assert.Equal("DH-20260913-002", (await db.DonHangBans.SingleAsync(d => d.Id == id2)).MaDonHang);
        Assert.Equal(23000m, don.TongTien);
        Assert.Equal("12 Láng Hạ", don.DiaChiGiao);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
        Assert.Equal(NguonDonHang.NoiBo, don.Nguon);
        Assert.Equal(5m, TonLo("LOTP_A"));      // lập đơn chưa trừ kho
    }

    [Fact]
    public async Task Tao_Don_Kiem_Tra_Du_Lieu()
    {
        Seed();
        using var db = MoDb();
        var svc = Svc(db);

        async Task<string> Loi(Action<DonHangBan> sua)
        {
            var d = Don((1, 1000));
            sua(d);
            var kq = await svc.TaoAsync(d);
            Assert.False(kq.ThanhCong);
            return kq.ThongBao;
        }

        Assert.Contains("khách hàng", await Loi(d => d.MaKhachHang = "KH_LA"));
        Assert.Contains("kho", await Loi(d => d.MaKho = ""));
        Assert.Contains("ít nhất một dòng", await Loi(d => d.Dong.Clear()));
        Assert.Contains("không phải thành phẩm", await Loi(d => d.Dong[0].MaThanhPham = "BOT_MI"));
        Assert.Contains("lớn hơn 0", await Loi(d => d.Dong[0].SoLuong = 0));
        Assert.Contains("không được âm", await Loi(d => d.Dong[0].DonGia = -1));
        Assert.Contains("Ngày giao", await Loi(d => d.NgayGiao = new DateOnly(2026, 9, 1)));
        Assert.Contains("NS_LA", await Loi(d => d.MaNguoiGiao = "NS_LA"));
        Assert.False(await db.DonHangBans.AnyAsync());
    }

    [Fact]
    public async Task Lay_Trang_Loc_Va_Phan_Trang_O_Csdl_Khong_Tai_Ca_Bang()
    {
        Seed();
        var id1 = await TaoAsync(Don((1, 1000)));   // ChoXacNhan
        var id2 = await TaoAsync(Don((1, 1000)));   // ChoXacNhan
        var id3 = await TaoAsync(Don((1, 1000)));
        Assert.True((await ChayAsync(s => s.XacNhanAsync(id3))).ThanhCong);
        Assert.True((await ChayAsync(s => s.XuatKhoAsync(id3, null, "NS01"))).ThanhCong);   // DangGiao, người giao NS01

        using var db = MoDb();
        var svc = Svc(db);

        // Lọc đúng 1 trạng thái + phân trang: 2 đơn ChoXacNhan, lấy trang 1 cỡ 1 -> đúng 1 bản ghi, tổng 2.
        var (trang1, tong1) = await svc.LayTrangAsync(TrangThaiDonHangBan.ChoXacNhan, false, null, null, null, null, 1, 1);
        Assert.Single(trang1);
        Assert.Equal(2, tong1);
        Assert.Equal(id2, trang1[0].Id);   // mới nhất trước (OrderByDescending Id khi cùng NgayGiao)

        var (trang2, tong2) = await svc.LayTrangAsync(TrangThaiDonHangBan.ChoXacNhan, false, null, null, null, null, 2, 1);
        Assert.Single(trang2);
        Assert.Equal(2, tong2);
        Assert.Equal(id1, trang2[0].Id);

        // choGiaoHang: không có đơn nào (id3 đã có người giao -> DangGiao, không phải ChoGiaoHang).
        var (choGiao, tongChoGiao) = await svc.LayTrangAsync(null, true, null, null, null, null, 1, 20);
        Assert.Empty(choGiao);
        Assert.Equal(0, tongChoGiao);

        // maNguoiGiao: đúng đơn của NS01, không phân biệt hoa/thường.
        var (cuaNs01, tongNs01) = await svc.LayTrangAsync(null, false, "ns01", null, null, null, 1, 20);
        var donCuaNs01 = Assert.Single(cuaNs01);
        Assert.Equal(id3, donCuaNs01.Id);
        Assert.Equal(1, tongNs01);
        Assert.Single(donCuaNs01.Dong);   // Include(Dong) vẫn nạp đủ dù đã bỏ AnhTongQuan
    }

    [Fact]
    public async Task Lay_Trang_Loc_Theo_Khoang_Ngay_Hen_Giao()
    {
        Seed();
        // Ngày tạo (CreatedAtUtc) tăng dần theo thứ tự tạo -> sắp giảm dần sẽ đảo lại.
        var baseTao = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var som = Don((1, 1000)); som.NgayGiao = new DateOnly(2026, 9, 13); som.CreatedAtUtc = baseTao.AddMinutes(1);
        var giua = Don((1, 1000)); giua.NgayGiao = new DateOnly(2026, 9, 15); giua.CreatedAtUtc = baseTao.AddMinutes(2);
        var muon = Don((1, 1000)); muon.NgayGiao = new DateOnly(2026, 9, 20); muon.CreatedAtUtc = baseTao.AddMinutes(3);
        var chuaHen = Don((1, 1000)); chuaHen.CreatedAtUtc = baseTao.AddMinutes(4);   // tạo mới nhất, NgayGiao null
        var idSom = await TaoAsync(som);
        var idGiua = await TaoAsync(giua);
        var idMuon = await TaoAsync(muon);
        var idChuaHen = await TaoAsync(chuaHen);

        using var db = MoDb();
        var svc = Svc(db);

        // Mặc định (không lọc): sắp theo Ngày TẠO giảm dần (đơn tạo gần nhất lên đầu), rồi đến Ngày hẹn.
        var (tatCa, tongTatCa) = await svc.LayTrangAsync(null, false, null, null, null, null, 1, 20);
        Assert.Equal(4, tongTatCa);
        Assert.Equal(new[] { idChuaHen, idMuon, idGiua, idSom }, tatCa.Select(d => d.Id));

        // Lọc khoảng 14/9 - 18/9: chỉ đơn "giua" (13/9 và 20/9 nằm ngoài, chưa có ngày hẹn cũng bị loại).
        var (khoang, tongKhoang) = await svc.LayTrangAsync(
            null, false, null, new DateOnly(2026, 9, 14), new DateOnly(2026, 9, 18), null, 1, 20);
        var donKhoang = Assert.Single(khoang);
        Assert.Equal(idGiua, donKhoang.Id);
        Assert.Equal(1, tongKhoang);

        // Chỉ có "từ ngày": lấy từ 15/9 trở đi.
        var (tuNgay, tongTuNgay) = await svc.LayTrangAsync(
            null, false, null, new DateOnly(2026, 9, 15), null, null, 1, 20);
        Assert.Equal(new[] { idMuon, idGiua }, tuNgay.Select(d => d.Id));
        Assert.Equal(2, tongTuNgay);
    }

    [Fact]
    public async Task Lay_Trang_Loc_Theo_Khach_Hang()
    {
        Seed();
        using (var db = MoDb())
        {
            db.KhachHangs.Add(new KhachHang { MaKhachHang = "KH02", TenKhachHang = "Cửa hàng B" });
            db.SaveChanges();
        }
        var idKh01 = await TaoAsync(Don((1, 1000)));
        var donKh02 = Don((1, 1000)); donKh02.MaKhachHang = "KH02";
        var idKh02 = await TaoAsync(donKh02);

        using var db2 = MoDb();
        var svc = Svc(db2);

        var (ketQua, tongSo) = await svc.LayTrangAsync(null, false, null, null, null, "KH02", 1, 20);
        var don = Assert.Single(ketQua);
        Assert.Equal(idKh02, don.Id);
        Assert.Equal(1, tongSo);

        var (tatCa, tongTatCa) = await svc.LayTrangAsync(null, false, null, null, null, null, 1, 20);
        Assert.Equal(2, tongTatCa);
        Assert.Equal(new[] { idKh01, idKh02 }, tatCa.Select(d => d.Id).OrderBy(x => x));
    }

    [Fact]
    public async Task Goi_Y_Xuat_Kho_FEFO_Cong_Don_Cac_Dong_Cung_Thanh_Pham()
    {
        Seed();
        var id = await TaoAsync(Don((4, 5000), (3, 5000)));

        using var db = MoDb();
        var goiY = await Svc(db).GoiYXuatKhoAsync(id);

        Assert.Equal(2, goiY.Count);
        // Dòng 1 lấy 4 từ lô hết hạn trước; dòng 2 lấy nốt 1 ở LOTP_A rồi 2 ở LOTP_B.
        Assert.Equal(new[] { ("LOTP_A", 4m), ("LOTP_B", 0m) }, goiY[0].Lo.Select(x => (x.MaLo, x.GoiY)));
        Assert.Equal(new[] { ("LOTP_A", 1m), ("LOTP_B", 2m) }, goiY[1].Lo.Select(x => (x.MaLo, x.GoiY)));
    }

    [Fact]
    public async Task Xuat_Kho_Theo_Goi_Y_Tru_Ton_Luu_Lo_Va_Chuyen_Dang_Giao()
    {
        Seed();
        var id = await TaoAsync(Don((4, 5000), (3, 5000)));

        var kq = await ChayAsync(s => s.XuatKhoAsync(id, null, "NS01"));
        Assert.True(kq.ThanhCong, kq.ThongBao);

        Assert.Equal(0m, TonLo("LOTP_A"));
        Assert.Equal(8m, TonLo("LOTP_B"));

        using var db = MoDb();
        var don = await db.DonHangBans.Include(d => d.Dong).ThenInclude(l => l.XuatLo).SingleAsync();
        Assert.Equal(TrangThaiDonHangBan.DangGiao, don.TrangThai);
        Assert.Equal("NS01", don.MaNguoiGiao);
        Assert.NotNull(don.ThoiGianXuatKhoUtc);
        Assert.Equal(3, don.Dong.SelectMany(l => l.XuatLo).Count());
        Assert.Equal(3, await db.KhoGiaoDichs.CountAsync(g => g.ChungTu == don.MaDonHang && g.Loai == LoaiGiaoDichKho.XuatBan));
    }

    [Fact]
    public async Task Xuat_Kho_Theo_Lo_Nguoi_Dung_Chon()
    {
        Seed();
        var id = await TaoAsync(Don((3, 5000)));
        int dongId;
        using (var db = MoDb()) dongId = (await db.DonHangBanDongs.SingleAsync()).Id;

        // Khách yêu cầu lô mới hơn: lấy cả 3 từ LOTP_B thay vì LOTP_A.
        var kq = await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(dongId, "LOTP_B", 3) }, null));
        Assert.True(kq.ThanhCong, kq.ThongBao);
        Assert.Equal(5m, TonLo("LOTP_A"));
        Assert.Equal(7m, TonLo("LOTP_B"));
    }

    [Fact]
    public async Task Sua_So_Luong_Don_Dang_Giao_Dieu_Chinh_Kho_Theo_Chenh_Lech()
    {
        Seed();
        var id = await TaoAsync(Don((6, 5000)));                         // 6 bánh
        Assert.True((await ChayAsync(s => s.XacNhanAsync(id))).ThanhCong);
        Assert.True((await ChayAsync(s => s.XuatKhoAsync(id, null, "NS01"))).ThanhCong);  // FEFO: LOTP_A 5 + LOTP_B 1
        Assert.Equal(0m, TonLo("LOTP_A"));
        Assert.Equal(9m, TonLo("LOTP_B"));

        int dongId;
        using (var db = MoDb()) dongId = (await db.DonHangBanDongs.SingleAsync()).Id;

        // GIẢM 6 -> 4: trả 2 về kho, lô HSD muộn (LOTP_B) trước rồi LOTP_A.
        var kqGiam = await ChayAsync(s => s.SuaSoLuongDaXuatKhoAsync(id, new[] { new SuaSoLuongDongRequest(dongId, 4) }));
        Assert.True(kqGiam.ThanhCong, kqGiam.ThongBao);
        Assert.Equal(1m, TonLo("LOTP_A"));                               // trả 1 về
        Assert.Equal(10m, TonLo("LOTP_B"));                             // trả 1 về (về đủ 10)
        using (var db = MoDb())
        {
            var dong = await db.DonHangBanDongs.Include(l => l.XuatLo).SingleAsync();
            Assert.Equal(4m, dong.SoLuong);
            Assert.Equal(4m, dong.XuatLo.Sum(x => x.SoLuong));           // phân bổ còn đúng 4 (LOTP_A)
        }

        // TĂNG 4 -> 7: trừ thêm 3 theo FEFO (LOTP_A 1 rồi LOTP_B 2).
        var kqTang = await ChayAsync(s => s.SuaSoLuongDaXuatKhoAsync(id, new[] { new SuaSoLuongDongRequest(dongId, 7) }));
        Assert.True(kqTang.ThanhCong, kqTang.ThongBao);
        Assert.Equal(0m, TonLo("LOTP_A"));
        Assert.Equal(8m, TonLo("LOTP_B"));
        using (var db = MoDb())
        {
            var dong = await db.DonHangBanDongs.Include(l => l.XuatLo).SingleAsync();
            Assert.Equal(7m, dong.SoLuong);
            Assert.Equal(7m, dong.XuatLo.Sum(x => x.SoLuong));
        }

        // Tăng vượt tồn -> chặn, không đổi gì.
        var kqThieu = await ChayAsync(s => s.SuaSoLuongDaXuatKhoAsync(id, new[] { new SuaSoLuongDongRequest(dongId, 100) }));
        Assert.False(kqThieu.ThanhCong);
        Assert.Contains("Không đủ tồn", kqThieu.ThongBao);
        Assert.Equal(8m, TonLo("LOTP_B"));                              // giữ nguyên

        // Đơn chưa xuất kho thì không dùng hàm này.
        var id2 = await TaoAsync(Don((1, 1000)));
        int dong2;
        using (var db = MoDb()) dong2 = (await db.DonHangBanDongs.SingleAsync(d => d.DonHangBanId == id2)).Id;
        Assert.Contains("đã xuất kho",
            (await ChayAsync(s => s.SuaSoLuongDaXuatKhoAsync(id2, new[] { new SuaSoLuongDongRequest(dong2, 2) }))).ThongBao);
    }

    [Fact]
    public async Task Xuat_Kho_Chan_Phan_Bo_Sai_Va_Khong_Tru_Gi()
    {
        Seed();
        var id = await TaoAsync(Don((6, 5000)));
        int dongId;
        using (var db = MoDb()) dongId = (await db.DonHangBanDongs.SingleAsync()).Id;

        Assert.Contains("cần đúng", (await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(dongId, "LOTP_B", 5) }, null))).ThongBao);
        Assert.Contains("chỉ còn", (await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(dongId, "LOTP_A", 6) }, null))).ThongBao);
        Assert.Contains("chỉ còn", (await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(dongId, "LO_LA", 6) }, null))).ThongBao);
        Assert.Contains("không thuộc đơn", (await ChayAsync(s => s.XuatKhoAsync(id, new[] { new PhanBoLoRequest(9999, "LOTP_B", 6) }, null))).ThongBao);

        // Đặt nhiều hơn tổng tồn -> gợi ý tự động cũng không đủ.
        var idLon = await TaoAsync(Don((20, 5000)));
        Assert.Contains("Không đủ tồn", (await ChayAsync(s => s.XuatKhoAsync(idLon, null, null))).ThongBao);

        Assert.Equal(5m, TonLo("LOTP_A"));
        Assert.Equal(10m, TonLo("LOTP_B"));
        using var db2 = MoDb();
        Assert.All(await db2.DonHangBans.ToListAsync(), d => Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, d.TrangThai));
    }

    [Fact]
    public async Task Huy_Khi_Dang_Giao_Tra_Hang_Ve_Dung_Lo()
    {
        Seed();
        var id = await TaoAsync(Don((7, 5000)));
        Assert.True((await ChayAsync(s => s.XuatKhoAsync(id, null, null))).ThanhCong);
        Assert.Equal(0m, TonLo("LOTP_A"));
        Assert.Equal(8m, TonLo("LOTP_B"));

        Assert.False((await ChayAsync(s => s.HuyAsync(id, "  "))).ThanhCong);     // bắt buộc lý do
        var kq = await ChayAsync(s => s.HuyAsync(id, "Khách đổi ý"));
        Assert.True(kq.ThanhCong, kq.ThongBao);
        Assert.Contains("trả hàng", kq.ThongBao);

        Assert.Equal(5m, TonLo("LOTP_A"));
        Assert.Equal(10m, TonLo("LOTP_B"));

        using var db = MoDb();
        var dao = await db.KhoGiaoDichs.Where(g => g.Loai == LoaiGiaoDichKho.HoanTacXuatBan).ToListAsync();
        Assert.Equal(2, dao.Count);
        Assert.Equal(GioVietNam.HomNay.AddDays(10), dao.Single(g => g.MaLo == "LOTP_A").HanSuDung);   // giữ HSD để FEFO đúng
        var don = await db.DonHangBans.SingleAsync();
        Assert.Equal(TrangThaiDonHangBan.DaHuy, don.TrangThai);
        Assert.Equal("Khách đổi ý", don.LyDoHuy);

        // Đơn đã xuất kho thì không xoá được (giữ lịch sử kho), không huỷ lần hai.
        Assert.False((await ChayAsync(s => s.XoaAsync(id))).ThanhCong);
        Assert.False((await ChayAsync(s => s.HuyAsync(id, "lần hai"))).ThanhCong);
        Assert.Equal(5m, TonLo("LOTP_A"));
    }

    [Fact]
    public async Task Vong_Doi_Trang_Thai_Dung_Thu_Tu()
    {
        Seed();
        var id = await TaoAsync(Don((2, 5000)));

        Assert.False((await ChayAsync(s => s.HoanTatGiaoAsync(id, AnhGiaoMau))).ThanhCong);   // chưa xuất kho
        Assert.True((await ChayAsync(s => s.XacNhanAsync(id))).ThanhCong);
        Assert.False((await ChayAsync(s => s.XacNhanAsync(id))).ThanhCong);      // không xác nhận hai lần
        Assert.True((await ChayAsync(s => s.XuatKhoAsync(id, null, "NS01"))).ThanhCong);   // chọn sẵn người giao -> Đang giao luôn
        Assert.False((await ChayAsync(s => s.XuatKhoAsync(id, null, null))).ThanhCong);   // không xuất kho hai lần

        var sua = Don((9, 1)); sua.Id = id;
        Assert.Contains("chưa xuất kho", (await ChayAsync(s => s.CapNhatAsync(sua))).ThongBao);

        Assert.True((await ChayAsync(s => s.HoanTatGiaoAsync(id, AnhGiaoMau))).ThanhCong);
        Assert.Contains("đã giao", (await ChayAsync(s => s.HuyAsync(id, "thử"))).ThongBao);
        Assert.Equal(3m, TonLo("LOTP_A"));                                          // chỉ trừ đúng 1 lần

        using var db = MoDb();
        var don = await db.DonHangBans.SingleAsync();
        Assert.Equal(TrangThaiDonHangBan.DaGiao, don.TrangThai);
        Assert.NotNull(don.ThoiGianGiaoUtc);
    }

    [Fact]
    public async Task Gui_Thong_Bao_Day_Dung_Buoc_Va_Dung_Quyen()
    {
        Seed();
        var push = new FakePushNotificationService();
        DonHangBanService SvcPush(AppDbContext db) =>
            new(db, new MaTuSinhService(db), new FakeHanoiCheckOrderCommandClient(), push);

        var don = Don((2, 5000));
        using (var db = MoDb())
        {
            var kq = await SvcPush(db).TaoAsync(don);
            Assert.True(kq.ThanhCong, kq.ThongBao);
        }
        var id = don.Id;

        using (var db = MoDb()) Assert.True((await SvcPush(db).XacNhanAsync(id)).ThanhCong);
        using (var db = MoDb()) Assert.True((await SvcPush(db).XuatKhoAsync(id, null, null)).ThanhCong);
        using (var db = MoDb()) Assert.True((await SvcPush(db).NhanDonAsync(id, "NS01")).ThanhCong);
        using (var db = MoDb()) Assert.True((await SvcPush(db).HoanTatGiaoAsync(id, AnhGiaoMau)).ThanhCong);

        Assert.Equal(4, push.DaGui.Count);
        // Tạo mới + xác nhận -> báo quản lý/nhập liệu; xuất kho (chưa chọn người giao) -> báo nhân viên giao
        // hàng; đã giao xong -> báo lại quản lý/nhập liệu.
        Assert.Equal(AppRoles.QuyenNhapLieu.Split(','), push.DaGui[0].VaiTro);
        Assert.Equal(AppRoles.QuyenNhapLieu.Split(','), push.DaGui[1].VaiTro);
        Assert.Equal(AppRoles.QuyenGiaoHang.Split(','), push.DaGui[2].VaiTro);
        Assert.Equal(AppRoles.QuyenNhapLieu.Split(','), push.DaGui[3].VaiTro);
        Assert.All(push.DaGui, g => Assert.Equal(CoSo, g.TenantId));
        Assert.All(push.DaGui, g => Assert.Equal(id.ToString(), g.DuLieu?["donHangId"]));
    }

    [Fact]
    public async Task Sua_Va_Xoa_Don_Chua_Xuat_Kho()
    {
        Seed();
        var id = await TaoAsync(Don((2, 5000), (1, 5000)));

        var ban = Don((5, 6000)); ban.Id = id; ban.GhiChu = "  giao sáng  "; ban.MaNguoiGiao = "NS01";
        var kq = await ChayAsync(s => s.CapNhatAsync(ban));
        Assert.True(kq.ThanhCong, kq.ThongBao);

        using (var db = MoDb())
        {
            var don = await db.DonHangBans.Include(d => d.Dong).SingleAsync();
            Assert.Equal("DH-20260913-001", don.MaDonHang);      // mã không đổi
            Assert.Equal(30000m, Assert.Single(don.Dong).ThanhTien);
            Assert.Equal("giao sáng", don.GhiChu);
            Assert.Equal("NS01", don.MaNguoiGiao);
        }

        Assert.True((await ChayAsync(s => s.XoaAsync(id))).ThanhCong);
        using var db2 = MoDb();
        Assert.False(await db2.DonHangBans.AnyAsync());
        Assert.False(await db2.DonHangBanDongs.AnyAsync());
    }
}
