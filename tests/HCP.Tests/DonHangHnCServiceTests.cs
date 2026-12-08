using HCP.Domain;
using HCP.Domain.Constants;
using HCP.Domain.Entities.Business;
using HCP.Domain.Enums;
using HCP.Infrastructure.HanoiCheck;
using HCP.Infrastructure.Persistence;
using HCP.Infrastructure.Services.BanHang;
using HCP.Infrastructure.Services.MaTuSinh;
using HCP.Infrastructure.Services.ThongBao;
using Microsoft.EntityFrameworkCore;

namespace HCP.Tests;

/// <summary>
/// Kiểm chứng việc biến đơn HanoiCheck (DonHangNhan) thành Đơn hàng bán: tự khớp/tạo khách trường học,
/// cập nhật khi ĐƠN CHƯA XUẤT KHO (giữ đơn giá) - kể cả đã "Đã xác nhận", chỉ gắn cờ từ khi "Đang giao",
/// tự huỷ khi HnC huỷ mà chưa xuất kho, gợi ý lô ưu tiên lô HnC đã phân bổ.
/// </summary>
public class DonHangHnCServiceTests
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

    private static DonHangHnCService Svc(AppDbContext db) =>
        new(db, new MaTuSinhService(db), new FakePushNotificationService());
    private static DonHangBanService SvcBan(AppDbContext db) =>
        new(db, new MaTuSinhService(db), new FakeHanoiCheckOrderCommandClient(), new FakePushNotificationService());

    /// <summary>Như <see cref="SvcBan"/> nhưng HanoiCheck NHẬN lệnh đổi trạng thái (mặc định của fake là
    /// "chưa cấu hình" - khi đó app bỏ qua bước đẩy nên không ghi lại trạng thái HnC).</summary>
    private static DonHangBanService SvcBanHnCOk(AppDbContext db) =>
        new(db, new MaTuSinhService(db),
            new FakeHanoiCheckOrderCommandClient { DoiTrangThai = (_, _) => OrderCommandResult.Ok() },
            new FakePushNotificationService());

    /// <summary>BANH_MI tồn LO_A 10 (HSD 20/09, hết hạn trước) và LO_B 10 (HSD 30/09); 2 kho; người giao VC-03.</summary>
    private void Seed()
    {
        using var db = MoDb();
        db.Products.Add(new Product { MaSanPham = "BANH_MI", TenSanPham = "Bánh mì", MaLoaiSp = "x", LoaiSanPham = LoaiSanPham.ThanhPham });
        db.Products.Add(new Product { MaSanPham = "BOT_MI", TenSanPham = "Bột mì", LoaiSanPham = LoaiSanPham.NguyenLieu });
        db.Warehouses.Add(new Warehouse { MaKho = "K-01", TenKho = "Kho 1", DiaChi = "HN" });
        db.Warehouses.Add(new Warehouse { MaKho = "K-02", TenKho = "Kho 2", DiaChi = "HN" });
        db.Staff.Add(new Staff { MaNhanSu = "VC-03", HoTen = "Người giao" });
        // Hạn dùng tương đối theo hôm nay: xuất kho chặn lô đã hết hạn.
        foreach (var (lo, hsd) in new[] { ("LO_A", GioVietNam.HomNay.AddDays(10)), ("LO_B", GioVietNam.HomNay.AddDays(20)) })
        {
            db.KhoGiaoDichs.Add(new KhoGiaoDich
            {
                MaSanPham = "BANH_MI", MaKho = "K-02", MaLo = lo, SoLuong = 10, HanSuDung = hsd,
                Loai = LoaiGiaoDichKho.NhapThanhPham, ThoiGianUtc = DateTime.UtcNow
            });
        }
        db.SaveChanges();
    }

    /// <summary>Ghi (hoặc thay) một đơn HanoiCheck như job kéo về.</summary>
    private void NhanDon(string ma, string truong, string trangThai, DateOnly? ngayGiao,
                         params (string MaSp, decimal SoLuong, string? MaLo, string? MaKho)[] dong)
    {
        using var db = MoDb();
        var cu = db.DonHangNhans.Include(d => d.Dong).ThenInclude(l => l.PhanBo).FirstOrDefault(d => d.MaDonHang == ma);
        if (cu is not null) db.DonHangNhans.Remove(cu);
        db.DonHangNhans.Add(new DonHangNhan
        {
            TenantId = CoSo, MaDonHang = ma, TenTruong = truong, TrangThai = trangThai, NgayGiao = ngayGiao,
            MaNguoiGiao = "VC-03", NgayTaoTrenHnC = new DateTime(2026, 9, 13, 10, 0, 0), DaLayChiTiet = true,
            LanDongBoUtc = DateTime.UtcNow,
            Dong = dong.Select(d => new DonHangNhanDong
            {
                TenantId = CoSo, MaSanPham = d.MaSp, TenSanPham = d.MaSp, SoLuong = d.SoLuong,
                PhanBo = d.MaLo is null ? new() : new() { new DonHangNhanPhanBo { TenantId = CoSo, MaLo = d.MaLo, MaKho = d.MaKho, SoLuong = d.SoLuong } }
            }).ToList()
        });
        db.SaveChanges();
    }

    private async Task<int> DongBoAsync()
    {
        using var db = MoDb();
        return await Svc(db).DongBoVaoDonHangBanAsync();
    }

    private DonHangBan LayDon(string maHnC)
    {
        using var db = MoDb();
        return db.DonHangBans.Include(d => d.Dong).Single(d => d.MaDonHnC == maHnC);
    }

    [Fact]
    public async Task Tao_Don_Ban_Tu_Don_HnC_Va_Tu_Tao_Khach_Truong_Hoc()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "DANG_CHUAN_BI", new DateOnly(2026, 9, 20),
                ("BANH_MI", 8, "LO_B", "K-02"), ("MON_LA", 5, null, null));

        Assert.Equal(1, await DongBoAsync());

        var don = LayDon("HNC-1");
        Assert.Equal(NguonDonHang.HanoiCheck, don.Nguon);
        Assert.Equal("DH-20260913-001", don.MaDonHang);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);   // app tự quản lý trạng thái
        Assert.Equal("DANG_CHUAN_BI", don.TrangThaiHnC);               // trạng thái HnC chỉ để đối chiếu
        Assert.Equal("K-02", don.MaKho);                               // kho HnC đã phân bổ
        Assert.Equal(new DateOnly(2026, 9, 20), don.NgayGiao);
        Assert.Equal("VC-03", don.MaNguoiGiao);
        var dong = Assert.Single(don.Dong);                            // dòng không khớp thành phẩm bị bỏ
        Assert.Equal(("BANH_MI", 8m, 0m), (dong.MaThanhPham, dong.SoLuong, dong.DonGia));
        Assert.Contains("MON_LA", don.GhiChu);

        using var db = MoDb();
        var khach = await db.KhachHangs.SingleAsync();
        Assert.Equal(("KH-0001", "MN Hoa Sen", LoaiKhachHang.TruongHoc), (khach.MaKhachHang, khach.TenKhachHang, khach.Loai));
        Assert.Equal(khach.MaKhachHang, don.MaKhachHang);
    }

    [Fact]
    public async Task Don_Moi_Tu_HnC_Gui_Thong_Bao_Cho_Quan_Ly_Nhap_Lieu()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 8, null, null));

        var push = new FakePushNotificationService();
        using (var db = MoDb())
            Assert.Equal(1, await new DonHangHnCService(db, new MaTuSinhService(db), push).DongBoVaoDonHangBanAsync());

        var gui = Assert.Single(push.DaGui);
        Assert.Equal(CoSo, gui.TenantId);
        Assert.Equal(AppRoles.QuyenNhapLieu.Split(','), gui.VaiTro);
        Assert.Contains("MN Hoa Sen", gui.NoiDung);
        Assert.Equal(LayDon("HNC-1").Id.ToString(), gui.DuLieu?["donHangId"]);
    }

    [Fact]
    public async Task Dong_Bo_Lai_Khong_Nhan_Ban_Va_Khop_Khach_Truong_Theo_Ten()
    {
        Seed();
        using (var db = MoDb())
        {
            db.KhachHangs.Add(new KhachHang { MaKhachHang = "KH01", TenKhachHang = "MN Hoa Sen", Loai = LoaiKhachHang.TruongHoc, DiaChi = "5 Hoa Sen" });
            await db.SaveChangesAsync();
        }
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 8, null, null));
        NhanDon("HNC-2", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 21), ("BANH_MI", 3, "LO_A", "K-02"));

        Assert.Equal(2, await DongBoAsync());
        Assert.Equal(0, await DongBoAsync());                          // chạy lại không đổi gì

        using var db2 = MoDb();
        Assert.Equal(2, await db2.DonHangBans.CountAsync());
        Assert.Single(await db2.KhachHangs.ToListAsync());             // không tạo trùng khách
        Assert.All(await db2.DonHangBans.ToListAsync(), d =>
        {
            Assert.Equal("KH01", d.MaKhachHang);
            Assert.Equal("5 Hoa Sen", d.DiaChiGiao);                   // HnC không có địa chỉ -> lấy của khách
        });
    }

    /// <summary>
    /// Trường vào sửa đơn sau khi NCC đã xác nhận: HanoiCheck tự đưa đơn về "Chờ xác nhận" để NCC duyệt lại
    /// nội dung mới. Đơn CHƯA XUẤT KHO thì hệ thống phải lùi theo, không thì hai bên lệch và lúc Xuất kho
    /// HnC từ chối (không cho nhảy từ "Chờ xác nhận" sang "Đang giao").
    /// </summary>
    [Fact]
    public async Task Truong_Sua_Don_Lam_HnC_Lui_Thi_Don_Quay_Ve_Cho_Xac_Nhan_Va_Bao_Nguoi_Nhap_Lieu()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 8, null, null));
        await DongBoAsync();
        var id = LayDon("HNC-1").Id;

        // NCC xác nhận -> đẩy DANG_CHUAN_BI sang HnC, và ghi lại ngay trạng thái HnC vừa đẩy.
        using (var db = MoDb()) Assert.True((await SvcBanHnCOk(db).XacNhanAsync(id)).ThanhCong);
        Assert.Equal("DANG_CHUAN_BI", LayDon("HNC-1").TrangThaiHnC);

        // Trường sửa số lượng -> HnC lùi đơn về CHO_XAC_NHAN.
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 11, null, null));

        var push = new FakePushNotificationService();
        using (var db = MoDb())
            Assert.Equal(1, await new DonHangHnCService(db, new MaTuSinhService(db), push).DongBoVaoDonHangBanAsync());

        var don = LayDon("HNC-1");
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);   // lùi theo HnC
        Assert.Equal("CHO_XAC_NHAN", don.TrangThaiHnC);
        Assert.Equal(11m, don.Dong.Single().SoLuong);                  // số lượng mới của trường đã được áp
        Assert.Contains(push.DaGui, g => g.TieuDe.Contains("xác nhận lại"));

        // Xác nhận lại thì đẩy DANG_CHUAN_BI lần nữa, hai bên khớp.
        using (var db = MoDb()) Assert.True((await SvcBanHnCOk(db).XacNhanAsync(id)).ThanhCong);
        Assert.Equal((TrangThaiDonHangBan.DaXacNhan, "DANG_CHUAN_BI"),
                     (LayDon("HNC-1").TrangThai, LayDon("HNC-1").TrangThaiHnC));
    }

    /// <summary>
    /// Chốt an toàn: lần đồng bộ chạy chen ngay sau lúc bấm Xác nhận dùng ảnh chụp HnC lấy TRƯỚC đó nên vẫn
    /// thấy CHO_XAC_NHAN. Phải nhìn trạng thái HnC có LÙI hay không, chứ nhìn giá trị mới thì sẽ lùi nhầm
    /// đơn vừa xác nhận (rồi lần xác nhận sau bị HnC trả 422 "Đang chuẩn bị sang Đang chuẩn bị").
    /// </summary>
    [Fact]
    public async Task HnC_Van_O_Cho_Xac_Nhan_Tu_Dau_Thi_Khong_Lui_Don_Vua_Xac_Nhan()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 8, null, null));
        await DongBoAsync();
        var id = LayDon("HNC-1").Id;

        using (var db = MoDb())
        {
            // Mô phỏng chưa kịp ghi trạng thái HnC (đơn cũ trước bản này, hoặc công tắc HnC tắt lúc xác nhận).
            var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
            don.TrangThai = TrangThaiDonHangBan.DaXacNhan;
            don.TrangThaiHnC = "CHO_XAC_NHAN";
            await db.SaveChangesAsync();
        }

        Assert.Equal(0, await DongBoAsync());
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, LayDon("HNC-1").TrangThai);
    }

    /// <summary>Trường được sửa đơn (đặc tả HnC v2.5 mục 11.a/11.c) tới sát lúc xác nhận nhận hàng, nên
    /// NCC vẫn đồng bộ lại được miễn đơn CHƯA XUẤT KHO - kể cả khi đã "Đã xác nhận" nội bộ.</summary>
    [Fact]
    public async Task HnC_Doi_Don_Cap_Nhat_Khi_Chua_Xuat_Kho_Ke_Ca_Da_Xac_Nhan_Giu_Don_Gia()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 8, null, null));
        await DongBoAsync();

        // NCC nhập đơn giá.
        using (var db = MoDb())
        {
            (await db.DonHangBanDongs.SingleAsync()).DonGia = 5000;
            await db.SaveChangesAsync();
        }

        // HnC đổi số lượng khi app còn Chờ xác nhận -> cập nhật, giữ đơn giá.
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 22), ("BANH_MI", 9, null, null));
        Assert.Equal(1, await DongBoAsync());
        var don = LayDon("HNC-1");
        Assert.Equal((9m, 5000m), (don.Dong.Single().SoLuong, don.Dong.Single().DonGia));
        Assert.Equal(new DateOnly(2026, 9, 22), don.NgayGiao);
        Assert.False(don.HnCCoThayDoi);

        using (var db = MoDb()) Assert.True((await SvcBan(db).XacNhanAsync(don.Id)).ThanhCong);

        // Đã xác nhận NHƯNG CHƯA XUẤT KHO: HnC đổi tiếp -> VẪN cập nhật, giữ đơn giá, không gắn cờ.
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 23), ("BANH_MI", 12, null, null));
        Assert.Equal(1, await DongBoAsync());
        don = LayDon("HNC-1");
        Assert.Equal((12m, 5000m), (don.Dong.Single().SoLuong, don.Dong.Single().DonGia));
        Assert.Equal(new DateOnly(2026, 9, 23), don.NgayGiao);
        Assert.False(don.HnCCoThayDoi);
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, don.TrangThai);   // trạng thái nội bộ không đổi

        // NCC xem lại và lưu đơn dù không có cờ - vẫn sửa được vì chưa xuất kho.
        using (var db = MoDb())
        {
            var ban = new DonHangBan
            {
                Id = don.Id, MaKhachHang = don.MaKhachHang, MaKho = don.MaKho, NgayDat = don.NgayDat, NgayGiao = don.NgayGiao,
                Dong = { new DonHangBanDong { MaThanhPham = "BANH_MI", SoLuong = 12, DonGia = 5000 } }
            };
            Assert.True((await SvcBan(db).CapNhatAsync(ban)).ThanhCong);
        }
    }

    /// <summary>Từ lúc xuất kho (Đang giao), tồn kho đã trừ theo đúng số lượng chốt lúc đó - HnC đổi
    /// tiếp thì KHÔNG tự ghi đè nữa (khác đoạn "chưa xuất kho" ở test trên), chỉ gắn cờ để NCC xử lý tay.</summary>
    [Fact]
    public async Task HnC_Doi_Don_Sau_Khi_Xuat_Kho_Chi_Gan_Co_Khong_Tu_Cap_Nhat()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 8, "LO_A", "K-02"));
        await DongBoAsync();
        var id = LayDon("HNC-1").Id;

        using (var db = MoDb()) Assert.True((await SvcBan(db).XacNhanAsync(id)).ThanhCong);
        using (var db = MoDb()) Assert.True((await SvcBan(db).XuatKhoAsync(id, null, null)).ThanhCong);

        // Đã xuất kho (Đang giao): HnC đổi số lượng -> KHÔNG tự cập nhật, chỉ gắn cờ.
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 25), ("BANH_MI", 20, null, null));
        await DongBoAsync();
        var don = LayDon("HNC-1");
        Assert.Equal(8m, don.Dong.Single().SoLuong);
        Assert.Equal(TrangThaiDonHangBan.DangGiao, don.TrangThai);
        Assert.True(don.HnCCoThayDoi);
    }

    [Fact]
    public async Task HnC_Huy_Thi_Tu_Huy_Neu_Chua_Xuat_Kho_Da_Xuat_Thi_Chi_Gan_Co()
    {
        Seed();
        NhanDon("HNC-A", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 2, "LO_A", "K-02"));
        NhanDon("HNC-B", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 3, "LO_A", "K-02"));
        await DongBoAsync();

        using (var db = MoDb()) Assert.True((await SvcBan(db).XuatKhoAsync(LayDon("HNC-B").Id, null, null)).ThanhCong);

        NhanDon("HNC-A", "MN Hoa Sen", "HUY", new DateOnly(2026, 9, 20), ("BANH_MI", 2, "LO_A", "K-02"));
        NhanDon("HNC-B", "MN Hoa Sen", "TU_CHOI", new DateOnly(2026, 9, 20), ("BANH_MI", 3, "LO_A", "K-02"));
        await DongBoAsync();

        var a = LayDon("HNC-A");
        Assert.Equal(TrangThaiDonHangBan.DaHuy, a.TrangThai);
        Assert.Contains("HanoiCheck", a.LyDoHuy);

        var b = LayDon("HNC-B");
        Assert.Equal(TrangThaiDonHangBan.DangGiao, b.TrangThai);       // không tự trả hàng về kho
        Assert.True(b.HnCCoThayDoi);
        Assert.Equal("TU_CHOI", b.TrangThaiHnC);

        // HnC "hồi sinh" đơn đã huỷ trong app -> app giữ nguyên Đã huỷ.
        NhanDon("HNC-A", "MN Hoa Sen", "CHO_XAC_NHAN", new DateOnly(2026, 9, 20), ("BANH_MI", 2, "LO_A", "K-02"));
        await DongBoAsync();
        Assert.Equal(TrangThaiDonHangBan.DaHuy, LayDon("HNC-A").TrangThai);
    }

    [Fact]
    public async Task Khong_Tao_Don_Khi_Khong_Dong_Nao_Khop_Hoac_HnC_Da_Huy()
    {
        Seed();
        NhanDon("HNC-1", "MN Hoa Sen", "CHO_XAC_NHAN", null, ("MON_LA", 5, null, null), ("BOT_MI", 1, null, null));
        NhanDon("HNC-2", "MN Cúc", "HUY", null, ("BANH_MI", 5, null, null));

        Assert.Equal(0, await DongBoAsync());
        using var db = MoDb();
        Assert.False(await db.DonHangBans.AnyAsync());
        Assert.False(await db.KhachHangs.AnyAsync());
    }

    [Fact]
    public async Task Goi_Y_Lo_Uu_Tien_Lo_HanoiCheck_Da_Phan_Bo_Va_Khong_Xoa_Duoc_Don_HnC()
    {
        Seed();
        // HnC phân bổ lô LO_B dù LO_A hết hạn trước.
        NhanDon("HNC-1", "MN Hoa Sen", "DANG_CHUAN_BI", new DateOnly(2026, 9, 20), ("BANH_MI", 8, "LO_B", "K-02"));
        await DongBoAsync();
        var id = LayDon("HNC-1").Id;

        using var db = MoDb();
        var goiY = Assert.Single(await SvcBan(db).GoiYXuatKhoAsync(id));
        Assert.Equal(("LO_B", 8m), (goiY.Lo[0].MaLo, goiY.Lo[0].GoiY));
        Assert.Equal(("LO_A", 0m), (goiY.Lo[1].MaLo, goiY.Lo[1].GoiY));

        var xoa = await SvcBan(db).XoaAsync(id);
        Assert.False(xoa.ThanhCong);
        Assert.Contains("HanoiCheck", xoa.ThongBao);
    }

    [Fact]
    public async Task Cung_Ma_San_Pham_Hai_Lan_Trong_Don_Giu_Rieng_Tung_Dong_Kem_Trace_Code()
    {
        Seed();
        using (var db = MoDb())
        {
            db.DonHangNhans.Add(new DonHangNhan
            {
                TenantId = CoSo, MaDonHang = "HNC-1", TenTruong = "MN Hoa Sen", TrangThai = "CHO_XAC_NHAN",
                NgayGiao = new DateOnly(2026, 9, 20), NgayTaoTrenHnC = new DateTime(2026, 9, 13, 10, 0, 0),
                DaLayChiTiet = true, LanDongBoUtc = DateTime.UtcNow,
                Dong = new List<DonHangNhanDong>
                {
                    new() { TenantId = CoSo, MaSanPham = "BANH_MI", TenSanPham = "BANH_MI", SoLuong = 8, MaTruyVet = "TX-01" },
                    new() { TenantId = CoSo, MaSanPham = "BANH_MI", TenSanPham = "BANH_MI", SoLuong = 5, MaTruyVet = "TX-02" }
                }
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await DongBoAsync());
        var don = LayDon("HNC-1");
        Assert.Equal(2, don.Dong.Count);        // KHÔNG gộp - giữ đúng 2 dòng gốc của HnC
        Assert.Equal(new (string, decimal, string?)[] { ("BANH_MI", 8m, "TX-01"), ("BANH_MI", 5m, "TX-02") },
            don.Dong.OrderBy(d => d.MaTruyVetHnC).Select(d => (d.MaThanhPham, d.SoLuong, d.MaTruyVetHnC)));
    }
}
