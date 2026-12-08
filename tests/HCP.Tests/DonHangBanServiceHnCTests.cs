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
/// Đẩy ngược xử lý đơn hàng HanoiCheck (Bước 4): Xác nhận đẩy "Đang chuẩn bị", Xuất kho đẩy process rồi
/// "Đang giao" TRƯỚC khi trừ tồn/đổi trạng thái nội bộ - lỗi thật ở 1 trong 2 bước thì không đổi gì cả.
/// </summary>
public class DonHangBanServiceHnCTests
{
    private const string CoSo = "coso-hnc";
    private readonly string _dbName = Guid.NewGuid().ToString();

    private AppDbContext MoDb()
    {
        var accessor = new TestMultiTenantContextAccessor();
        accessor.SetTenant(CoSo);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(_dbName).Options;
        return new AppDbContext(accessor, options);
    }

    /// <summary>BANH_MI tồn 1 lô LO1 = 10 ở KHO01. Đơn nguồn HanoiCheck "NCC-001", 2 dòng cùng mã thành phẩm
    /// nhưng trace_code khác nhau (mô phỏng 1 sản phẩm xuất hiện 2 lần trong đơn HnC).</summary>
    private int Seed()
    {
        using var db = MoDb();
        db.Products.Add(new Product { MaSanPham = "BANH_MI", TenSanPham = "Bánh mì", MaLoaiSp = "x",
                                      LoaiSanPham = LoaiSanPham.ThanhPham, DonViTinh = "cái" });
        db.Warehouses.Add(new Warehouse { MaKho = "KHO01", TenKho = "Kho", DiaChi = "HN" });
        db.KhachHangs.Add(new KhachHang { MaKhachHang = "KH01", TenKhachHang = "Trường A" });
        db.Staff.Add(new Staff { MaNhanSu = "NS01", HoTen = "Người giao" });
        db.KhoGiaoDichs.Add(new KhoGiaoDich
        {
            MaSanPham = "BANH_MI", MaKho = "KHO01", MaLo = "LO1", SoLuong = 10,
            Loai = LoaiGiaoDichKho.NhapThanhPham, ThoiGianUtc = DateTime.UtcNow
        });
        var don = new DonHangBan
        {
            MaKhachHang = "KH01", MaKho = "KHO01", MaDonHang = "DH-001", NgayDat = new DateOnly(2026, 9, 16),
            Nguon = NguonDonHang.HanoiCheck, MaDonHnC = "NCC-001", TrangThai = TrangThaiDonHangBan.ChoXacNhan,
            Dong = new List<DonHangBanDong>
            {
                new() { MaThanhPham = "BANH_MI", SoLuong = 4, DonGia = 0, MaTruyVetHnC = "TRACE-1" },
                new() { MaThanhPham = "BANH_MI", SoLuong = 3, DonGia = 0, MaTruyVetHnC = "TRACE-2" }
            }
        };
        db.DonHangBans.Add(don);
        db.SaveChanges();
        return don.Id;
    }

    private static DonHangBanService Svc(AppDbContext db, FakeHanoiCheckOrderCommandClient fake) =>
        new(db, new MaTuSinhService(db), fake, new FakePushNotificationService());

    [Fact]
    public async Task Xac_Nhan_Day_Dang_Chuan_Bi_Sang_HanoiCheck()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient();
        var goiDung = new List<(string MaDon, string TrangThai)>();
        fake.DoiTrangThai = (maDon, tt) => { goiDung.Add((maDon, tt)); return OrderCommandResult.Ok(); };

        using var db = MoDb();
        var kq = await Svc(db, fake).XacNhanAsync(id);
        Assert.True(kq.ThanhCong, kq.ThongBao);
        Assert.Equal(("NCC-001", "DANG_CHUAN_BI"), Assert.Single(goiDung));

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, don.TrangThai);
    }

    /// <summary>HnC đã ở "Đang chuẩn bị" (cơ sở xử lý thẳng trên cổng HnC): bấm Xác nhận KHÔNG đẩy lại DANG_CHUAN_BI
    /// (sẽ bị HnC từ chối làm đơn kẹt) mà coi như đã xác nhận, chỉ cập nhật nội bộ sang Đã xác nhận.</summary>
    [Fact]
    public async Task Xac_Nhan_Khi_HnC_Da_Dang_Chuan_Bi_Thi_Bo_Qua_Day_Khong_Bi_Ket()
    {
        var id = Seed();
        using (var db = MoDb())
        {
            var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
            don.TrangThaiHnC = "DANG_CHUAN_BI";
            await db.SaveChangesAsync();
        }

        // Fake báo lỗi NẾU bị gọi đẩy trạng thái -> dùng để chứng minh đã bỏ qua bước đẩy.
        var daGoiDay = false;
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            DoiTrangThai = (_, _) => { daGoiDay = true; return OrderCommandResult.Loi("Không thể chuyển từ Đang chuẩn bị sang Đang chuẩn bị"); }
        };

        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).XacNhanAsync(id);
            Assert.True(kq.ThanhCong, kq.ThongBao);
        }
        Assert.False(daGoiDay);   // không đẩy lại DANG_CHUAN_BI

        using var db2 = MoDb();
        var donSau = await db2.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, donSau.TrangThai);
    }

    [Fact]
    public async Task Xac_Nhan_Loi_HanoiCheck_Thi_Khong_Doi_Trang_Thai_Noi_Bo()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient { DoiTrangThai = (_, _) => OrderCommandResult.Loi("HnC từ chối") };

        using var db = MoDb();
        var kq = await Svc(db, fake).XacNhanAsync(id);
        Assert.False(kq.ThanhCong);
        Assert.Contains("HnC từ chối", kq.ThongBao);

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
    }

    [Fact]
    public async Task Xac_Nhan_Cong_Tac_Tat_Van_Xac_Nhan_Noi_Bo()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient(); // mặc định ChuaCauHinh

        using var db = MoDb();
        var kq = await Svc(db, fake).XacNhanAsync(id);
        Assert.True(kq.ThanhCong, kq.ThongBao);
        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, don.TrangThai);
    }

    /// <summary>Thêm DonHangNhan "NCC-001" khớp đơn seed - tái hiện đúng bảng nguồn job đồng bộ ghi.</summary>
    private void SeedDonHangNhan(bool daLayChiTiet, params decimal?[] soLuongTungDong)
    {
        using var db = MoDb();
        db.DonHangNhans.Add(new DonHangNhan
        {
            TenantId = CoSo, MaDonHang = "NCC-001", DaLayChiTiet = daLayChiTiet,
            Dong = soLuongTungDong.Select(sl => new DonHangNhanDong
            {
                TenantId = CoSo, MaSanPham = "BANH_MI", SoLuong = sl
            }).ToList()
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Xac_Nhan_Chan_Khi_Don_HnC_Chua_Lay_Xong_Chi_Tiet()
    {
        var id = Seed();
        SeedDonHangNhan(daLayChiTiet: false);
        var fake = new FakeHanoiCheckOrderCommandClient();

        using var db = MoDb();
        var kq = await Svc(db, fake).XacNhanAsync(id);
        Assert.False(kq.ThanhCong);
        Assert.Contains("chưa lấy xong chi tiết", kq.ThongBao);

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
    }

    [Fact]
    public async Task Xac_Nhan_Chan_Khi_Con_Dong_Chua_Co_So_Luong()
    {
        var id = Seed();
        // Đã lấy chi tiết một lần nhưng còn 1 dòng chưa có số lượng (VD trường vừa thêm mặt hàng).
        SeedDonHangNhan(daLayChiTiet: true, 4m, null);
        var fake = new FakeHanoiCheckOrderCommandClient();

        using var db = MoDb();
        var kq = await Svc(db, fake).XacNhanAsync(id);
        Assert.False(kq.ThanhCong);
        Assert.Contains("chưa lấy xong chi tiết", kq.ThongBao);

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
    }

    [Fact]
    public async Task Xac_Nhan_Duoc_Khi_Da_Lay_Du_Chi_Tiet()
    {
        var id = Seed();
        SeedDonHangNhan(daLayChiTiet: true, 4m, 3m);
        var fake = new FakeHanoiCheckOrderCommandClient { DoiTrangThai = (_, _) => OrderCommandResult.Ok() };

        using var db = MoDb();
        var kq = await Svc(db, fake).XacNhanAsync(id);
        Assert.True(kq.ThanhCong, kq.ThongBao);

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, don.TrangThai);
    }

    /// <summary>Tái hiện lỗi thật gặp trên production 18/09: mặt hàng thứ 2 của đơn được tạo thẳng
    /// trên HanoiCheck TRƯỚC, hệ thống chưa có trong danh mục lúc đồng bộ nên bị bỏ (đơn chỉ còn 1
    /// dòng) - sau đó thêm mặt hàng vào danh mục thì phải CHẶN xác nhận, không được lặng lẽ bỏ qua.</summary>
    [Fact]
    public async Task Xac_Nhan_Chan_Khi_Mat_Hang_Da_Duoc_Them_Vao_Danh_Muc_Nhung_Chua_Vao_Don()
    {
        var id = Seed();
        using (var db = MoDb())
        {
            db.Products.Add(new Product { MaSanPham = "BANH_NGOT", TenSanPham = "Bánh ngọt", MaLoaiSp = "x",
                                          LoaiSanPham = LoaiSanPham.ThanhPham, DonViTinh = "cái" });
            db.DonHangNhans.Add(new DonHangNhan
            {
                TenantId = CoSo, MaDonHang = "NCC-001", DaLayChiTiet = true,
                Dong = new List<DonHangNhanDong>
                {
                    new() { TenantId = CoSo, MaSanPham = "BANH_MI", SoLuong = 7 },
                    new() { TenantId = CoSo, MaSanPham = "BANH_NGOT", TenSanPham = "Bánh ngọt", SoLuong = 5 },
                }
            });
            db.SaveChanges();
        }
        var fake = new FakeHanoiCheckOrderCommandClient();

        using var db2 = MoDb();
        var kq = await Svc(db2, fake).XacNhanAsync(id);
        Assert.False(kq.ThanhCong);
        Assert.Contains("BANH_NGOT", kq.ThongBao);
        Assert.Contains("chưa được đưa vào đơn", kq.ThongBao);

        var don = await db2.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
    }

    /// <summary>Mặt hàng thiếu nhưng VẪN CHƯA có trong danh mục (chưa kịp thêm) - không chặn được gì
    /// (không có cách sửa), giữ hành vi cũ: vẫn xác nhận được, ghi chú đã cảnh báo sẵn trên đơn.</summary>
    [Fact]
    public async Task Xac_Nhan_Duoc_Khi_Mat_Hang_Thieu_Van_Chua_Co_Trong_Danh_Muc()
    {
        var id = Seed();
        using (var db = MoDb())
        {
            db.DonHangNhans.Add(new DonHangNhan
            {
                TenantId = CoSo, MaDonHang = "NCC-001", DaLayChiTiet = true,
                Dong = new List<DonHangNhanDong>
                {
                    new() { TenantId = CoSo, MaSanPham = "BANH_MI", SoLuong = 7 },
                    new() { TenantId = CoSo, MaSanPham = "CHUA_CO_TRONG_DANH_MUC", SoLuong = 5 },
                }
            });
            db.SaveChanges();
        }
        var fake = new FakeHanoiCheckOrderCommandClient { DoiTrangThai = (_, _) => OrderCommandResult.Ok() };

        using var db2 = MoDb();
        var kq = await Svc(db2, fake).XacNhanAsync(id);
        Assert.True(kq.ThanhCong, kq.ThongBao);

        var don = await db2.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DaXacNhan, don.TrangThai);
    }

    [Fact]
    public async Task Xuat_Kho_Day_Process_Roi_Status_Dung_Thu_Tu_Kem_Trace_Code_Tung_Dong()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient();
        var thuTuGoi = new List<string>();
        ProcessOrderRequest? noiDungDaGui = null;
        fake.XuLyDon = (maDon, req) => { thuTuGoi.Add("process:" + maDon); noiDungDaGui = req; return OrderCommandResult.Ok(); };
        fake.DoiTrangThai = (maDon, tt) => { thuTuGoi.Add($"status:{maDon}:{tt}"); return OrderCommandResult.Ok(); };

        using var db = MoDb();
        var kq = await Svc(db, fake).XuatKhoAsync(id, null, "NS01", "Giao trước 7h", null);
        Assert.True(kq.ThanhCong, kq.ThongBao);

        Assert.Equal(new[] { "process:NCC-001", "status:NCC-001:DANG_GIAO" }, thuTuGoi);
        Assert.NotNull(noiDungDaGui);
        Assert.Equal("NS01", noiDungDaGui!.MaNguoiGiao);
        Assert.Equal("Giao trước 7h", noiDungDaGui.GhiChu);
        Assert.Equal(2, noiDungDaGui.ChiTiet.Count);
        Assert.Equal(new[] { "TRACE-1", "TRACE-2" }, noiDungDaGui.ChiTiet.Select(c => c.TraceCode).OrderBy(x => x));
        var dong1 = noiDungDaGui.ChiTiet.Single(c => c.TraceCode == "TRACE-1");
        Assert.Equal(new[] { ("LO1", "KHO01", 4m) }, dong1.PhanBo.Select(p => (p.MaLo, p.MaKho, p.SoLuong)));

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DangGiao, don.TrangThai);
        Assert.Equal(3m, await db.KhoGiaoDichs.Where(g => g.MaLo == "LO1").SumAsync(g => g.SoLuong)); // 10 - 7
    }

    [Fact]
    public async Task Don_Cu_Chua_Co_Trace_Code_Thi_Gui_Ma_Thuc_Pham_Thay_The()
    {
        var id = Seed();
        using (var db = MoDb())
        {
            // Đơn kéo về trước khi hệ thống lưu mã truy vết (hoặc chưa lấy được chi tiết đơn).
            var don = await db.DonHangBans.Include(d => d.Dong).SingleAsync(d => d.Id == id);
            foreach (var l in don.Dong) l.MaTruyVetHnC = null;
            await db.SaveChangesAsync();
        }

        var fake = new FakeHanoiCheckOrderCommandClient();
        ProcessOrderRequest? daGui = null;
        fake.XuLyDon = (_, req) => { daGui = req; return OrderCommandResult.Ok(); };
        fake.DoiTrangThai = (_, _) => OrderCommandResult.Ok();

        using var db2 = MoDb();
        var kq = await Svc(db2, fake).XuatKhoAsync(id, null, "NS01");
        Assert.True(kq.ThanhCong, kq.ThongBao);

        // Gộp 2 dòng cùng thực phẩm thành MỘT dòng (HanoiCheck đòi mã thực phẩm chỉ xuất hiện một lần).
        var dong = Assert.Single(daGui!.ChiTiet);
        Assert.Null(dong.TraceCode);
        Assert.Equal("BANH_MI", dong.MaThucPham);
        Assert.Equal(7m, dong.PhanBo.Sum(p => p.SoLuong));
    }

    [Fact]
    public async Task Xuat_Kho_Loi_Process_Thi_Khong_Tru_Kho_Khong_Doi_Trang_Thai()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient { XuLyDon = (_, _) => OrderCommandResult.Loi("422 thiếu dữ liệu") };

        using var db = MoDb();
        var kq = await Svc(db, fake).XuatKhoAsync(id, null, "NS01");
        Assert.False(kq.ThanhCong);
        Assert.Contains("422 thiếu dữ liệu", kq.ThongBao);

        Assert.Equal(10m, await db.KhoGiaoDichs.Where(g => g.MaLo == "LO1").SumAsync(g => g.SoLuong)); // chưa trừ gì
        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
        Assert.Null(don.ThoiGianXuatKhoUtc);
    }

    [Fact]
    public async Task Xuat_Kho_Loi_Status_Thi_Khong_Tru_Kho_Khong_Doi_Trang_Thai()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Loi("Đơn chưa có người giao")
        };

        using var db = MoDb();
        var kq = await Svc(db, fake).XuatKhoAsync(id, null, "NS01");
        Assert.False(kq.ThanhCong);
        Assert.Contains("Đơn chưa có người giao", kq.ThongBao);

        Assert.Equal(10m, await db.KhoGiaoDichs.Where(g => g.MaLo == "LO1").SumAsync(g => g.SoLuong));
        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.ChoXacNhan, don.TrangThai);
    }

    /// <summary>Xuất kho KHÔNG chọn người giao: vẫn đẩy "process" (khai nguồn hàng, trừ tồn ngay) nhưng KHÔNG
    /// đẩy "status" (HnC bắt buộc đã có người giao mới cho chuyển "Đang giao") - đơn chuyển "Chờ giao hàng".
    /// Nhân viên "Nhận giao hàng" mới đẩy nốt người giao + status "Đang giao".</summary>
    [Fact]
    public async Task Xuat_Kho_Khong_Chon_Nguoi_Giao_Thi_Cho_Giao_Hang_Nhan_Don_Moi_Day_Status()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient();
        var thuTuGoi = new List<string>();
        fake.XuLyDon = (maDon, req) =>
        {
            thuTuGoi.Add("process:" + maDon + ":" + (req.MaNguoiGiao ?? "(null)"));
            return OrderCommandResult.Ok();
        };
        fake.DoiTrangThai = (maDon, tt) => { thuTuGoi.Add($"status:{maDon}:{tt}"); return OrderCommandResult.Ok(); };

        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).XuatKhoAsync(id, null, null);
            Assert.True(kq.ThanhCong, kq.ThongBao);
        }
        // Chỉ "process" (khai nguồn hàng) - KHÔNG có "status" vì chưa có người giao.
        Assert.Equal(new[] { "process:NCC-001:(null)" }, thuTuGoi);

        using (var db = MoDb())
        {
            var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
            Assert.Equal(TrangThaiDonHangBan.ChoGiaoHang, don.TrangThai);
            Assert.Null(don.MaNguoiGiao);
            Assert.NotNull(don.ThoiGianXuatKhoUtc);
            // Hàng đã thật sự rời kho dù chưa có người giao.
            Assert.Equal(3m, await db.KhoGiaoDichs.Where(g => g.MaLo == "LO1").SumAsync(g => g.SoLuong));
        }

        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).NhanDonAsync(id, "NS01");
            Assert.True(kq.ThanhCong, kq.ThongBao);
        }
        Assert.Equal(new[] { "process:NCC-001:(null)", "process:NCC-001:NS01", "status:NCC-001:DANG_GIAO" }, thuTuGoi);

        using var db2 = MoDb();
        var donSau = await db2.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DangGiao, donSau.TrangThai);
        Assert.Equal("NS01", donSau.MaNguoiGiao);
    }

    /// <summary>v2.7 (A5): chuyển "Đã giao" phải gửi kèm chi_tiet (số lượng giao TỪNG dòng, giao đủ số đặt, định danh
    /// bằng trace_code) và 1-10 ảnh giao hàng trong cùng lần gọi status DA_GIAO.</summary>
    [Fact]
    public async Task Hoan_Tat_Giao_Day_DA_GIAO_Kem_ChiTiet_So_Luong_Va_Anh_Giao()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Ok()
        };

        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, "NS01")).ThanhCong);   // -> Đang giao

        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).HoanTatGiaoAsync(id, DonHangBanServiceTests.AnhGiaoMau);
            Assert.True(kq.ThanhCong, kq.ThongBao);
        }

        Assert.NotNull(fake.GiaoHangCuoi);
        // 2 dòng trace_code khác nhau -> 2 phần tử chi_tiet, giao đủ số đặt (4 và 3), không ghi chú thiếu.
        var chiTiet = fake.GiaoHangCuoi!.ChiTiet.OrderBy(c => c.TraceCode).ToList();
        Assert.Equal(2, chiTiet.Count);
        Assert.Equal(("TRACE-1", 4m), (chiTiet[0].TraceCode, chiTiet[0].SoLuongGiao));
        Assert.Equal(("TRACE-2", 3m), (chiTiet[1].TraceCode, chiTiet[1].SoLuongGiao));
        Assert.All(chiTiet, c => Assert.Null(c.GhiChu));
        // Dòng có trace_code thì KHÔNG kèm ma_thuc_pham/ma_mon_an.
        Assert.All(chiTiet, c => { Assert.Null(c.MaThucPham); Assert.Null(c.MaMonAn); });
        Assert.Single(fake.GiaoHangCuoi!.AnhGiaoHang);
    }

    [Fact]
    public async Task Xuat_Kho_Cong_Tac_Tat_Van_Xuat_Kho_Noi_Bo_Khong_Goi_HanoiCheck()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient(); // mặc định ChuaCauHinh, không set callback
        var goiProcess = false;
        fake.XuLyDon = (_, _) => { goiProcess = true; return OrderCommandResult.ChuaCauHinhKq("tắt"); };

        using var db = MoDb();
        var kq = await Svc(db, fake).XuatKhoAsync(id, null, "NS01");
        Assert.True(kq.ThanhCong, kq.ThongBao);
        Assert.True(goiProcess);   // process vẫn được gọi (để thử), chỉ status bị bỏ qua vì ChuaCauHinh

        var don = await db.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal(TrangThaiDonHangBan.DangGiao, don.TrangThai);
    }

    // ===== v2.7.1 (DV11 mục l): nguồn hàng đã khai phải CÒN hợp lệ mới chuyển được trạng thái =====

    /// <summary>Kho của đơn bị xoá sau khi xuất kho -> không đẩy "Đang giao", báo rõ ngay tại app.</summary>
    [Fact]
    public async Task v271_Kho_Cua_Don_Bi_Xoa_Thi_Khong_Nhan_Don_Duoc()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Ok()
        };

        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, null)).ThanhCong);   // -> Chờ giao hàng

        using (var db = MoDb())
        {
            db.Warehouses.RemoveRange(db.Warehouses.Where(k => k.MaKho == "KHO01"));
            db.SaveChanges();
        }

        using var db2 = MoDb();
        var kq = await Svc(db2, fake).NhanDonAsync(id, "NS01");
        Assert.False(kq.ThanhCong, kq.ThongBao);
        Assert.Contains("không còn tồn tại", kq.ThongBao);
    }

    /// <summary>Lô đã khai bị gỡ khỏi kho của đơn -> không đẩy "Đã giao".</summary>
    [Fact]
    public async Task v271_Lo_Khong_Con_Gan_Vao_Kho_Da_Khai_Thi_Khong_Hoan_Tat_Giao_Duoc()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Ok()
        };

        using (var db = MoDb())
        {
            // Lô LO1 có trong danh mục nhưng chỉ gán vào KHO02 (đơn khai xuất từ KHO01).
            db.Warehouses.Add(new Warehouse { MaKho = "KHO02", TenKho = "Kho 2", DiaChi = "HN" });
            db.Batches.Add(new Batch
            {
                MaLo = "LO1", MaSanPham = "BANH_MI", TenLo = "Lô 1", NgayNhap = new DateOnly(2026, 9, 16),
                DanhSachKho = { new BatchWarehouse { MaKho = "KHO02" } }
            });
            db.SaveChanges();
        }

        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, "NS01")).ThanhCong);   // -> Đang giao

        using var db2 = MoDb();
        var kq = await Svc(db2, fake).HoanTatGiaoAsync(id, DonHangBanServiceTests.AnhGiaoMau);
        Assert.False(kq.ThanhCong, kq.ThongBao);
        Assert.Contains("không còn được gán vào kho", kq.ThongBao);
    }

    // ===== Đổi người giao / khai lại nguồn hàng cho đơn đã xuất kho =====

    /// <summary>Quản trị đổi người giao khi đơn ĐANG GIAO: báo sang HnC qua process, KHÔNG gửi chi_tiet nên
    /// nguồn hàng đã khai giữ nguyên (đặc tả khoá phan_bo từ lúc "Đang giao").</summary>
    [Fact]
    public async Task Doi_Nguoi_Giao_Khi_Dang_Giao_Bao_Sang_HnC_Va_Khong_Dung_Toi_Nguon_Hang()
    {
        var id = Seed();
        using (var db = MoDb())
        {
            db.Staff.Add(new Staff { MaNhanSu = "NS02", HoTen = "Người giao 2" });
            db.SaveChanges();
        }

        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Ok()
        };
        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, "NS01")).ThanhCong);   // -> Đang giao

        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).DoiNguoiGiaoAsync(id, "NS02");
            Assert.True(kq.ThanhCong, kq.ThongBao);
            Assert.Contains("Người giao 2", kq.ThongBao);
        }

        // chi_tiet rỗng -> client bỏ hẳn khoá khi gửi, nên nguồn hàng đã khai bên HnC không bị đụng tới.
        Assert.Empty(fake.XuLyDonCuoi!.ChiTiet);
        Assert.Equal("NS02", fake.XuLyDonCuoi!.MaNguoiGiao);

        using var db2 = MoDb();
        var don = await db2.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal("NS02", don.MaNguoiGiao);
        Assert.Equal(TrangThaiDonHangBan.DangGiao, don.TrangThai);
    }

    /// <summary>Đơn "Chờ giao hàng" (xuất kho chưa có người giao): chỉ định người giao thì đẩy nốt DANG_GIAO.</summary>
    [Fact]
    public async Task Chi_Dinh_Nguoi_Giao_Cho_Don_Cho_Giao_Hang_Thi_Chuyen_Dang_Giao()
    {
        var id = Seed();
        var trangThaiDaDay = new List<string>();
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, tt) => { trangThaiDaDay.Add(tt); return OrderCommandResult.Ok(); }
        };
        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, null)).ThanhCong);   // -> Chờ giao hàng

        using (var db = MoDb())
            Assert.True((await Svc(db, fake).DoiNguoiGiaoAsync(id, "NS01")).ThanhCong);

        Assert.Equal(new[] { "DANG_GIAO" }, trangThaiDaDay);

        using var db2 = MoDb();
        var don = await db2.DonHangBans.SingleAsync(d => d.Id == id);
        Assert.Equal((TrangThaiDonHangBan.DangGiao, "NS01", "DANG_GIAO"),
                     (don.TrangThai, don.MaNguoiGiao, don.TrangThaiHnC));
    }

    /// <summary>HnC từ chối thì KHÔNG đổi gì trong hệ thống - bấm lại được.</summary>
    [Fact]
    public async Task Doi_Nguoi_Giao_Loi_HnC_Thi_Giu_Nguyen_Nguoi_Giao_Cu()
    {
        var id = Seed();
        using (var db = MoDb())
        {
            db.Staff.Add(new Staff { MaNhanSu = "NS02", HoTen = "Người giao 2" });
            db.SaveChanges();
        }

        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Ok()
        };
        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, "NS01")).ThanhCong);

        fake.XuLyDon = (_, _) => OrderCommandResult.Loi("HnC từ chối");
        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).DoiNguoiGiaoAsync(id, "NS02");
            Assert.False(kq.ThanhCong);
            Assert.Contains("HnC từ chối", kq.ThongBao);
        }

        using var db2 = MoDb();
        Assert.Equal("NS01", (await db2.DonHangBans.SingleAsync(d => d.Id == id)).MaNguoiGiao);
    }

    /// <summary>Khai lại nguồn hàng gửi đúng phân bổ đang lưu, kèm người giao hiện tại (gửi null là HnC bỏ người giao).</summary>
    [Fact]
    public async Task Khai_Lai_Nguon_Hang_Gui_Dung_Phan_Bo_Dang_Luu()
    {
        var id = Seed();
        var fake = new FakeHanoiCheckOrderCommandClient
        {
            XuLyDon = (_, _) => OrderCommandResult.Ok(),
            DoiTrangThai = (_, _) => OrderCommandResult.Ok()
        };
        using (var db = MoDb())
            Assert.True((await Svc(db, fake).XuatKhoAsync(id, null, "NS01")).ThanhCong);

        using (var db = MoDb())
        {
            var kq = await Svc(db, fake).KhaiLaiNguonHangAsync(id);
            Assert.True(kq.ThanhCong, kq.ThongBao);
        }

        Assert.Equal("NS01", fake.XuLyDonCuoi!.MaNguoiGiao);
        var chiTiet = fake.XuLyDonCuoi!.ChiTiet;
        Assert.Equal(2, chiTiet.Count);                                  // 2 dòng trace_code
        Assert.All(chiTiet, l => Assert.Equal("KHO01", l.PhanBo.Single().MaKho));
        Assert.All(chiTiet, l => Assert.Equal("LO1", l.PhanBo.Single().MaLo));
        Assert.Equal(7m, chiTiet.Sum(l => l.PhanBo.Sum(p => p.SoLuong)));  // 4 + 3
    }
}
