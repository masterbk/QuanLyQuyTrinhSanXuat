using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using Finbuckle.MultiTenant.EntityFrameworkCore;
using HCP.Domain.Entities.Business;
using HCP.Domain.Entities.Infrastructure;
using HCP.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HCP.Infrastructure.Persistence;

/// <summary>
/// DbContext chính: dữ liệu Identity + toàn bộ dữ liệu nghiệp vụ của các cơ sở.
///
/// Mọi entity được đánh dấu .IsMultiTenant() sẽ tự động:
///   - được gán TenantId khi ghi (SaveChanges gọi EnforceMultiTenant),
///   - bị lọc theo TenantId hiện tại khi đọc (global query filter).
/// Đây là hàng rào chống rò rỉ dữ liệu chéo giữa các cơ sở. Xem HCP.Tests/TenantIsolationTests.
///
/// CỐ Ý KHÔNG kế thừa MultiTenantIdentityDbContext: lớp đó lọc luôn cả bảng Identity
/// (thậm chí chèn TenantId vào khoá chính của AspNetUserLogins). Điều đó phá vỡ đăng nhập,
/// vì lúc xác thực chưa hề có tenant context - claim tenantId chỉ tồn tại SAU khi đăng nhập
/// thành công. Bảng Identity vì vậy để ở phạm vi toàn hệ thống; việc người dùng thuộc cơ sở nào
/// do cột ApplicationUser.TenantId và tầng ứng dụng kiểm soát.
/// </summary>
public class AppDbContext : IdentityDbContext<ApplicationUser>, IMultiTenantDbContext
{
    private readonly IMultiTenantContextAccessor _multiTenantContextAccessor;

    public AppDbContext(IMultiTenantContextAccessor multiTenantContextAccessor,
                        DbContextOptions<AppDbContext> options)
        : base(options)
    {
        _multiTenantContextAccessor = multiTenantContextAccessor;
    }

    public ITenantInfo? TenantInfo => _multiTenantContextAccessor.MultiTenantContext?.TenantInfo;

    /// <summary>Gán TenantId khác tenant đang đăng nhập -> NÉM LỖI, không âm thầm bỏ qua.
    /// Chốt chặn cuối cùng nếu tầng ứng dụng để lọt request giả mạo Id.</summary>
    public TenantMismatchMode TenantMismatchMode => TenantMismatchMode.Throw;

    /// <summary>Chưa gán TenantId khi tạo mới -> tự điền theo tenant đang đăng nhập.</summary>
    public TenantNotSetMode TenantNotSetMode => TenantNotSetMode.Overwrite;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        this.EnforceMultiTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
                                               CancellationToken cancellationToken = default)
    {
        this.EnforceMultiTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // --- Bảng hạ tầng (không lọc theo tenant: job nền và platform admin cần truy vấn xuyên tenant) ---
    public DbSet<TenantHnCCredential> TenantHnCCredentials => Set<TenantHnCCredential>();
    public DbSet<TenantOAuthToken> TenantOAuthTokens => Set<TenantOAuthToken>();
    public DbSet<SyncOutboxItem> SyncOutboxItems => Set<SyncOutboxItem>();
    public DbSet<SystemLogEntry> SystemLogs => Set<SystemLogEntry>();
    public DbSet<MobileRefreshToken> MobileRefreshTokens => Set<MobileRefreshToken>();
    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();

    // Đơn hàng NHẬN VỀ từ HnC (chiều kéo). Job nền ghi -> KHÔNG lọc theo tenant tự động,
    // TenantId gán/lọc tường minh (giống SyncOutbox/SystemLog).
    public DbSet<DonHangNhan> DonHangNhans => Set<DonHangNhan>();
    public DbSet<DonHangNhanDong> DonHangNhanDongs => Set<DonHangNhanDong>();
    public DbSet<DonHangNhanPhanBo> DonHangNhanPhanBos => Set<DonHangNhanPhanBo>();

    // --- Bảng nghiệp vụ (LỌC theo tenant) ---
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Facility> Facilities => Set<Facility>();
    public DbSet<BoDemMa> BoDemMas => Set<BoDemMa>();
    public DbSet<ProductionStep> ProductionSteps => Set<ProductionStep>();
    public DbSet<ProductionProcess> ProductionProcesses => Set<ProductionProcess>();
    public DbSet<ProcessStepLine> ProcessStepLines => Set<ProcessStepLine>();
    public DbSet<SubSupplier> SubSuppliers => Set<SubSupplier>();
    public DbSet<SubSupplierFoodGroup> SubSupplierFoodGroups => Set<SubSupplierFoodGroup>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<KhoGiaoDich> KhoGiaoDichs => Set<KhoGiaoDich>();
    public DbSet<DinhMucNguyenLieu> DinhMucNguyenLieus => Set<DinhMucNguyenLieu>();
    public DbSet<LenhSanXuat> LenhSanXuats => Set<LenhSanXuat>();
    public DbSet<LenhSanXuatSanPham> LenhSanXuatSanPhams => Set<LenhSanXuatSanPham>();
    public DbSet<LenhSanXuatKhau> LenhSanXuatKhaus => Set<LenhSanXuatKhau>();
    public DbSet<LenhSanXuatTieuHao> LenhSanXuatTieuHaos => Set<LenhSanXuatTieuHao>();
    public DbSet<LenhSanXuatAnh> LenhSanXuatAnhs => Set<LenhSanXuatAnh>();
    public DbSet<LenhSanXuatThamGia> LenhSanXuatThamGias => Set<LenhSanXuatThamGia>();
    public DbSet<KhachHang> KhachHangs => Set<KhachHang>();
    public DbSet<DonHangBan> DonHangBans => Set<DonHangBan>();
    public DbSet<DonHangBanDong> DonHangBanDongs => Set<DonHangBanDong>();
    public DbSet<DonHangBanXuatLo> DonHangBanXuatLos => Set<DonHangBanXuatLo>();
    public DbSet<DonHangBanAnh> DonHangBanAnhs => Set<DonHangBanAnh>();
    public DbSet<Batch> Batches => Set<Batch>();
    public DbSet<BatchWarehouse> BatchWarehouses => Set<BatchWarehouse>();
    public DbSet<BatchStep> BatchSteps => Set<BatchStep>();
    public DbSet<BatchFile> BatchFiles => Set<BatchFile>();
    public DbSet<Dish> Dishes => Set<Dish>();
    public DbSet<DishIngredient> DishIngredients => Set<DishIngredient>();
    public DbSet<DishStep> DishSteps => Set<DishStep>();
    public DbSet<DishFile> DishFiles => Set<DishFile>();
    public DbSet<Menu> Menus => Set<Menu>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<TruongHocHnC> TruongHocHnCs => Set<TruongHocHnC>();
    public DbSet<BieuMau> BieuMaus => Set<BieuMau>();
    public DbSet<TruongBieuMau> TruongBieuMaus => Set<TruongBieuMau>();
    public DbSet<HangMucBieuMau> HangMucBieuMaus => Set<HangMucBieuMau>();
    public DbSet<CaiDatInBieuMau> CaiDatInBieuMaus => Set<CaiDatInBieuMau>();
    public DbSet<PhanQuyenBieuMau> PhanQuyenBieuMaus => Set<PhanQuyenBieuMau>();
    public DbSet<PhieuGhiNhan> PhieuGhiNhans => Set<PhieuGhiNhan>();
    public DbSet<DongGhiNhan> DongGhiNhans => Set<DongGhiNhan>();

    /// <summary>Danh mục do HanoiCheck ban hành - dùng chung mọi cơ sở, KHÔNG lọc theo tenant.</summary>
    public DbSet<StandardFoodCategory> StandardFoodCategories => Set<StandardFoodCategory>();
    public DbSet<DonViTinhHnC> DonViTinhHnCs => Set<DonViTinhHnC>();
    public DbSet<NhomTuoiHnC> NhomTuoiHnCs => Set<NhomTuoiHnC>();
    public DbSet<BuaAnHnC> BuaAnHnCs => Set<BuaAnHnC>();

    // TODO (Giai đoạn 3+): Staff, Product, Batch, Dish, Order...
    // Mỗi entity nghiệp vụ PHẢI kế thừa TenantEntity và gọi .IsMultiTenant() ở dưới.

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Người dùng thuộc về tenant nào - lọc để TenantAdmin chỉ thấy nhân sự cơ sở mình.
        // (PlatformSuperAdmin có TenantId null nên không nằm trong bất kỳ tenant nào.)
        builder.Entity<ApplicationUser>(b =>
        {
            b.Property(u => u.TenantId).HasMaxLength(64);
            b.Property(u => u.HoTen).HasMaxLength(255);
            b.HasIndex(u => u.TenantId);
            b.HasIndex(u => new { u.TenantId, u.NhanSuId });
        });

        // Bảng Tenants do TenantStoreDbContext sở hữu (đó là sổ đăng ký cơ sở).
        // AppDbContext không map lại, nếu không EF sẽ sinh thêm một bảng "Tenant" trùng lặp
        // qua các navigation bên dưới. Ràng buộc giữa 2 context được đảm bảo ở tầng ứng dụng.
        builder.Ignore<Tenant>();

        builder.Entity<TenantHnCCredential>(b =>
        {
            b.ToTable("TenantHnCCredentials");
            b.HasKey(c => c.TenantId);
            b.Ignore(c => c.Tenant);
            b.Property(c => c.TenantId).HasMaxLength(64);
            b.Property(c => c.BaseUrl).HasMaxLength(500).IsRequired();
            b.Property(c => c.ClientId).HasMaxLength(255).IsRequired();
            b.Property(c => c.ClientSecretEncrypted).HasMaxLength(2000).IsRequired();
            b.Property(c => c.HmacSecretEncrypted).HasMaxLength(2000).IsRequired();
            b.Property(c => c.LoiXacThucGanNhat).HasMaxLength(2000);
        });

        builder.Entity<TenantOAuthToken>(b =>
        {
            b.ToTable("TenantOAuthTokens");
            b.HasKey(t => t.TenantId);
            b.Ignore(t => t.Tenant);
            b.Property(t => t.TenantId).HasMaxLength(64);
            b.Property(t => t.AccessToken).HasMaxLength(4000).IsRequired();
            b.Property(t => t.RefreshToken).HasMaxLength(4000).IsRequired();
        });

        builder.Entity<SyncOutboxItem>(b =>
        {
            b.ToTable("SyncOutbox");
            b.Property(o => o.TenantId).HasMaxLength(64).IsRequired();
            b.Property(o => o.EntityType).HasMaxLength(100).IsRequired();
            b.Property(o => o.EntityKey).HasMaxLength(255).IsRequired();
            b.Property(o => o.LastError).HasMaxLength(4000);

            // Job nền quét theo (Status, NextRetryAt) rồi gom theo TenantId.
            b.HasIndex(o => new { o.Status, o.NextRetryAtUtc });
            b.HasIndex(o => new { o.TenantId, o.EntityType, o.EntityKey });
            // Màn Nhật ký đồng bộ phân trang: lọc tenant + sắp theo ngày tạo giảm dần.
            b.HasIndex(o => new { o.TenantId, o.CreatedAtUtc });
        });

        builder.Entity<SystemLogEntry>(b =>
        {
            b.ToTable("SystemLogs");
            b.Property(l => l.TenantId).HasMaxLength(64);
            b.Property(l => l.Level).HasMaxLength(32).IsRequired();
            b.Property(l => l.Message).HasMaxLength(4000).IsRequired();
            b.Property(l => l.HttpMethod).HasMaxLength(10);
            b.Property(l => l.RequestUrl).HasMaxLength(1000);
            b.Property(l => l.UserId).HasMaxLength(450);

            // Truy vấn nhật ký theo cơ sở và theo thời gian (log giữ tối thiểu 2 năm).
            b.HasIndex(l => new { l.TenantId, l.TimestampUtc });
        });

        // --- Entity nghiệp vụ: BẮT BUỘC .IsMultiTenant() để cách ly dữ liệu giữa các cơ sở ---
        var warehouse = builder.Entity<Warehouse>();
        warehouse.ToTable("Warehouses");
        warehouse.Property(w => w.MaKho).HasMaxLength(255).IsRequired();
        warehouse.Property(w => w.TenKho).HasMaxLength(255).IsRequired();
        warehouse.Property(w => w.DiaChi).HasMaxLength(255).IsRequired();
        warehouse.Property(w => w.DienTich).HasPrecision(8, 2);

        // Mã kho chỉ cần duy nhất TRONG một cơ sở, không phải toàn hệ thống.
        // AdjustUniqueIndexes() tự thêm TenantId vào index để đảm bảo điều đó.
        warehouse.HasIndex(w => w.MaKho).IsUnique();
        warehouse.IsMultiTenant().AdjustUniqueIndexes();

        // Bộ đếm sinh mã: mỗi cơ sở một dãy riêng cho từng khoá; GiaTri là concurrency token để
        // hai người tạo cùng lúc không nhận trùng số (xem MaTuSinhService).
        var boDem = builder.Entity<BoDemMa>();
        boDem.ToTable("BoDemMa");
        boDem.Property(b => b.Khoa).HasMaxLength(64).IsRequired();
        boDem.Property(b => b.GiaTri).IsConcurrencyToken();
        boDem.HasIndex(b => b.Khoa).IsUnique();
        boDem.IsMultiTenant().AdjustUniqueIndexes();

        var facility = builder.Entity<Facility>();
        facility.ToTable("Facilities");
        facility.Property(f => f.MaCoSo).HasMaxLength(255).IsRequired();
        facility.Property(f => f.TenCoSo).HasMaxLength(255).IsRequired();
        facility.Property(f => f.DiaChi).HasMaxLength(255);
        facility.HasIndex(f => f.MaCoSo).IsUnique();
        facility.IsMultiTenant().AdjustUniqueIndexes();

        var step = builder.Entity<ProductionStep>();
        step.ToTable("ProductionSteps");
        step.Property(s => s.MaKhau).HasMaxLength(255).IsRequired();
        step.Property(s => s.TenKhau).HasMaxLength(255).IsRequired();
        step.Property(s => s.GhiChu).HasMaxLength(1000);
        step.HasIndex(s => s.MaKhau).IsUnique();
        step.IsMultiTenant().AdjustUniqueIndexes();

        var process = builder.Entity<ProductionProcess>();
        process.ToTable("ProductionProcesses");
        process.Property(p => p.MaQuyTrinh).HasMaxLength(255).IsRequired();
        process.Property(p => p.TenQuyTrinh).HasMaxLength(255).IsRequired();
        process.Property(p => p.LoaiApDung).HasMaxLength(10).IsRequired().HasDefaultValue(LoaiQuyTrinh.ThucPham);
        process.HasMany(p => p.DanhSachKhau)
               .WithOne(l => l.ProductionProcess!)
               .HasForeignKey(l => l.ProductionProcessId)
               .OnDelete(DeleteBehavior.Cascade);
        process.HasIndex(p => p.MaQuyTrinh).IsUnique();
        process.IsMultiTenant().AdjustUniqueIndexes();

        // Bảng con CŨNG phải lọc theo tenant. Nếu chỉ dựa vào quy trình cha, một truy vấn
        // trực tiếp vào bảng này (vd đếm quy trình đang dùng một mã khâu) sẽ quét dữ liệu
        // của mọi cơ sở - mã khâu là mã chuẩn nên trùng nhau giữa các cơ sở là chuyện thường.
        var stepLine = builder.Entity<ProcessStepLine>();
        stepLine.ToTable("ProcessStepLines");
        stepLine.Property(l => l.MaKhau).HasMaxLength(255).IsRequired();
        stepLine.HasIndex(l => new { l.ProductionProcessId, l.ThuTu });
        stepLine.IsMultiTenant();

        var subSupplier = builder.Entity<SubSupplier>();
        subSupplier.ToTable("SubSuppliers");
        subSupplier.Property(s => s.MaNccDauVao).HasMaxLength(255).IsRequired();
        subSupplier.Property(s => s.Ten).HasMaxLength(255).IsRequired();
        subSupplier.Property(s => s.MaSoThue).HasMaxLength(20);
        subSupplier.Property(s => s.DiaChi).HasMaxLength(500);
        subSupplier.Property(s => s.DienThoai).HasMaxLength(20);
        subSupplier.Property(s => s.AttpTenGiay).HasMaxLength(255);
        subSupplier.Property(s => s.AttpSoGiay).HasMaxLength(255);
        subSupplier.Property(s => s.HopDongSo).HasMaxLength(255);
        subSupplier.Ignore(s => s.CoGiayChungNhanAttp);
        subSupplier.Ignore(s => s.CoHopDong);
        subSupplier.HasMany(s => s.NhomThucPham)
                   .WithOne(g => g.SubSupplier!)
                   .HasForeignKey(g => g.SubSupplierId)
                   .OnDelete(DeleteBehavior.Cascade);
        subSupplier.HasIndex(s => s.MaNccDauVao).IsUnique();
        subSupplier.IsMultiTenant().AdjustUniqueIndexes();

        var foodGroup = builder.Entity<SubSupplierFoodGroup>();
        foodGroup.ToTable("SubSupplierFoodGroups");
        foodGroup.Property(g => g.MaNhom).HasMaxLength(100).IsRequired();
        foodGroup.HasIndex(g => new { g.SubSupplierId, g.MaNhom }).IsUnique();
        foodGroup.IsMultiTenant().AdjustUniqueIndexes();

        var staff = builder.Entity<Staff>();
        staff.ToTable("Staff");
        staff.Property(s => s.MaNhanSu).HasMaxLength(255).IsRequired();
        staff.Property(s => s.HoTen).HasMaxLength(255).IsRequired();
        staff.Property(s => s.ViTri).HasMaxLength(255);
        staff.Property(s => s.DiaChi).HasMaxLength(500);
        staff.Property(s => s.DienThoai).HasMaxLength(20);
        // CccdEncrypted giữ bản mã hoá; Cccd (plaintext) chỉ ở bộ nhớ, không map DB.
        staff.Property(s => s.CccdEncrypted).HasMaxLength(2000);
        staff.Ignore(s => s.Cccd);
        staff.Ignore(s => s.CoGiayKhamSucKhoe);
        staff.Ignore(s => s.CoChungNhanAttp);
        staff.Property(s => s.PhuongTien).HasMaxLength(255);
        staff.Property(s => s.BienSo).HasMaxLength(50);
        staff.Property(s => s.KskSoGiay).HasMaxLength(255);
        staff.Property(s => s.KskNoiKham).HasMaxLength(255);
        staff.Property(s => s.AttpSoChungNhan).HasMaxLength(255);
        staff.Property(s => s.AttpCoQuanCap).HasMaxLength(255);
        staff.HasIndex(s => s.MaNhanSu).IsUnique();
        staff.IsMultiTenant().AdjustUniqueIndexes();

        var product = builder.Entity<Product>();
        product.ToTable("Products");
        product.Property(p => p.MaSanPham).HasMaxLength(255).IsRequired();
        product.Property(p => p.TenSanPham).HasMaxLength(255).IsRequired();
        product.Property(p => p.MaLoaiSp).HasMaxLength(100).IsRequired();
        product.Property(p => p.MaThucPhamChuan).HasMaxLength(100);
        product.Property(p => p.Gtin).HasMaxLength(50);
        product.Property(p => p.QuocGia).HasMaxLength(100);
        product.Property(p => p.MoTa).HasMaxLength(2000);
        product.Property(p => p.MaQuyTrinh).HasMaxLength(255);
        product.Property(p => p.DonViTinh).HasMaxLength(50);
        product.Property(p => p.TonToiThieu).HasPrecision(18, 3);
        product.Property(p => p.QuyDoiGam).HasPrecision(18, 3);
        product.Property(p => p.HeSoThaiBoPhanTram).HasPrecision(5, 2);
        product.Property(p => p.HeSoThaiBoGam).HasPrecision(18, 3);
        product.HasMany(p => p.DanhSachDinhMuc).WithOne(d => d.Product!)
               .HasForeignKey(d => d.ProductId).OnDelete(DeleteBehavior.Cascade);
        product.HasIndex(p => p.MaSanPham).IsUnique();
        product.IsMultiTenant().AdjustUniqueIndexes();

        var dinhMuc = builder.Entity<DinhMucNguyenLieu>();
        dinhMuc.ToTable("DinhMucNguyenLieu");
        dinhMuc.Property(d => d.MaNguyenLieu).HasMaxLength(255).IsRequired();
        dinhMuc.Property(d => d.SoLuong).HasPrecision(18, 4);
        dinhMuc.Property(d => d.HaoHutPhanTram).HasPrecision(5, 2);
        dinhMuc.HasIndex(d => new { d.ProductId, d.MaNguyenLieu }).IsUnique();
        dinhMuc.IsMultiTenant().AdjustUniqueIndexes();

        var lenhSX = builder.Entity<LenhSanXuat>();
        lenhSX.ToTable("LenhSanXuat");
        lenhSX.Property(l => l.MaLenh).HasMaxLength(255).IsRequired();
        lenhSX.Property(l => l.MaKho).HasMaxLength(255).IsRequired();
        lenhSX.Property(l => l.GhiChu).HasMaxLength(1000);
        lenhSX.Property(l => l.LyDoHuy).HasMaxLength(500);
        lenhSX.HasMany(l => l.SanPham).WithOne(s => s.LenhSanXuat!)
              .HasForeignKey(s => s.LenhSanXuatId).OnDelete(DeleteBehavior.Cascade);
        lenhSX.HasIndex(l => l.MaLenh).IsUnique();
        lenhSX.IsMultiTenant().AdjustUniqueIndexes();

        var lenhThamGia = builder.Entity<LenhSanXuatThamGia>();
        lenhThamGia.ToTable("LenhSanXuatThamGia");
        lenhThamGia.Property(t => t.MaNhanSu).HasMaxLength(255).IsRequired();
        lenhThamGia.Property(t => t.HoTen).HasMaxLength(255);
        lenhThamGia.HasOne(t => t.LenhSanXuat).WithMany(l => l.ThamGia)
                   .HasForeignKey(t => t.LenhSanXuatId).OnDelete(DeleteBehavior.Cascade);
        lenhThamGia.HasIndex(t => new { t.LenhSanXuatId, t.MaNhanSu }).IsUnique();
        lenhThamGia.IsMultiTenant().AdjustUniqueIndexes();

        var lenhSP = builder.Entity<LenhSanXuatSanPham>();
        lenhSP.ToTable("LenhSanXuatSanPham");
        lenhSP.Property(s => s.MaThanhPham).HasMaxLength(255).IsRequired();
        lenhSP.Property(s => s.MaLoThanhPham).HasMaxLength(255).IsRequired();
        lenhSP.Property(s => s.MaQuyTrinh).HasMaxLength(255).IsRequired();
        lenhSP.Property(s => s.MaLoDaTao).HasMaxLength(255);
        lenhSP.Property(s => s.SoLuong).HasPrecision(18, 3);
        lenhSP.HasMany(s => s.Khau).WithOne(k => k.LenhSanXuatSanPham!)
              .HasForeignKey(k => k.LenhSanXuatSanPhamId).OnDelete(DeleteBehavior.Cascade);
        lenhSP.HasMany(s => s.TieuHao).WithOne(t => t.LenhSanXuatSanPham!)
              .HasForeignKey(t => t.LenhSanXuatSanPhamId).OnDelete(DeleteBehavior.Cascade);
        lenhSP.HasMany(s => s.Anh).WithOne(a => a.LenhSanXuatSanPham!)
              .HasForeignKey(a => a.LenhSanXuatSanPhamId).OnDelete(DeleteBehavior.Cascade);
        lenhSP.HasIndex(s => s.LenhSanXuatId);
        lenhSP.IsMultiTenant();

        var lenhKhau = builder.Entity<LenhSanXuatKhau>();
        lenhKhau.ToTable("LenhSanXuatKhau");
        lenhKhau.Property(k => k.MaKhau).HasMaxLength(255).IsRequired();
        lenhKhau.Property(k => k.MaCoSo).HasMaxLength(255).IsRequired();
        lenhKhau.Property(k => k.NguoiThucHienCsv).HasMaxLength(1000).IsRequired();
        lenhKhau.Property(k => k.GhiChu).HasMaxLength(1000);
        lenhKhau.Ignore(k => k.NguoiThucHien);
        lenhKhau.HasIndex(k => k.LenhSanXuatSanPhamId);
        lenhKhau.IsMultiTenant();

        var tieuHao = builder.Entity<LenhSanXuatTieuHao>();
        tieuHao.ToTable("LenhSanXuatTieuHao");
        tieuHao.Property(t => t.MaNguyenLieu).HasMaxLength(255).IsRequired();
        tieuHao.Property(t => t.MaLo).HasMaxLength(255).IsRequired();
        tieuHao.Property(t => t.SoLuong).HasPrecision(18, 4);
        tieuHao.HasIndex(t => t.LenhSanXuatSanPhamId);
        tieuHao.IsMultiTenant();

        var lenhAnh = builder.Entity<LenhSanXuatAnh>();
        lenhAnh.ToTable("LenhSanXuatAnh");
        lenhAnh.Property(a => a.MaFile).HasMaxLength(255).IsRequired();
        lenhAnh.Property(a => a.TenFile).HasMaxLength(255).IsRequired();
        lenhAnh.Property(a => a.DuongDan).HasMaxLength(1000).IsRequired();
        lenhAnh.HasIndex(a => a.LenhSanXuatSanPhamId);
        lenhAnh.IsMultiTenant();

        // --- Bán hàng: khách hàng + phiếu xuất bán ---
        var khachHang = builder.Entity<KhachHang>();
        khachHang.ToTable("KhachHangs");
        khachHang.Property(k => k.MaKhachHang).HasMaxLength(255).IsRequired();
        khachHang.Property(k => k.TenKhachHang).HasMaxLength(255).IsRequired();
        khachHang.Property(k => k.DienThoai).HasMaxLength(20);
        khachHang.Property(k => k.DiaChi).HasMaxLength(500);
        khachHang.Property(k => k.GhiChu).HasMaxLength(1000);
        khachHang.Property(k => k.MaTruongHnC).HasMaxLength(255);
        khachHang.HasIndex(k => k.MaKhachHang).IsUnique();
        khachHang.IsMultiTenant().AdjustUniqueIndexes();

        // --- Đơn hàng bán (mọi khách hàng; đơn từ HanoiCheck cũng dùng mô hình này) ---
        var donBan = builder.Entity<DonHangBan>();
        donBan.ToTable("DonHangBan");
        donBan.Property(d => d.MaTraCuu).HasMaxLength(32);
        donBan.HasIndex(d => d.MaTraCuu);   // trang tra cứu công khai tìm theo mã này
        donBan.Property(d => d.MaDonHang).HasMaxLength(255).IsRequired();
        donBan.Property(d => d.MaKhachHang).HasMaxLength(255).IsRequired();
        donBan.Property(d => d.MaKho).HasMaxLength(255).IsRequired();
        donBan.Property(d => d.DiaChiGiao).HasMaxLength(500);
        donBan.Property(d => d.MaNguoiGiao).HasMaxLength(255);
        donBan.Property(d => d.MaDonHnC).HasMaxLength(255);
        donBan.Property(d => d.TrangThaiHnC).HasMaxLength(50);
        donBan.Property(d => d.GhiChu).HasMaxLength(1000);
        donBan.Property(d => d.LyDoHuy).HasMaxLength(500);
        donBan.Ignore(d => d.TongTien);
        donBan.HasMany(d => d.Dong).WithOne(l => l.DonHangBan!)
              .HasForeignKey(l => l.DonHangBanId).OnDelete(DeleteBehavior.Cascade);
        donBan.HasMany(d => d.AnhTongQuan).WithOne(a => a.DonHangBan!)
              .HasForeignKey(a => a.DonHangBanId).OnDelete(DeleteBehavior.Cascade);
        donBan.HasIndex(d => d.MaDonHang).IsUnique();
        donBan.HasIndex(d => d.MaKhachHang);
        donBan.HasIndex(d => d.MaDonHnC);
        // Danh sách đơn phân trang: lọc theo tenant + sắp theo ngày tạo (CreatedAtUtc giảm dần) -> index này
        // cho SQL lấy trang đầu không phải sắp cả bảng (tránh chậm/timeout khi đơn nhiều).
        donBan.HasIndex(d => new { d.TenantId, d.CreatedAtUtc });
        donBan.IsMultiTenant().AdjustUniqueIndexes();

        var donBanDong = builder.Entity<DonHangBanDong>();
        donBanDong.ToTable("DonHangBanDong");
        donBanDong.Property(l => l.MaThanhPham).HasMaxLength(255).IsRequired();
        donBanDong.Property(l => l.MaTruyVetHnC).HasMaxLength(255);
        donBanDong.Property(l => l.SoLuong).HasPrecision(18, 3);
        donBanDong.Property(l => l.DonGia).HasPrecision(18, 2);
        donBanDong.Property(l => l.GhiChu).HasMaxLength(500);
        donBanDong.Ignore(l => l.ThanhTien);
        donBanDong.HasMany(l => l.XuatLo).WithOne(x => x.DonHangBanDong!)
                  .HasForeignKey(x => x.DonHangBanDongId).OnDelete(DeleteBehavior.Cascade);
        donBanDong.HasIndex(l => l.DonHangBanId);
        donBanDong.IsMultiTenant();

        var donBanLo = builder.Entity<DonHangBanXuatLo>();
        donBanLo.ToTable("DonHangBanXuatLo");
        donBanLo.Property(x => x.MaLo).HasMaxLength(255).IsRequired();
        donBanLo.Property(x => x.SoLuong).HasPrecision(18, 3);
        donBanLo.HasIndex(x => x.DonHangBanDongId);
        donBanLo.IsMultiTenant();

        var donBanAnh = builder.Entity<DonHangBanAnh>();
        donBanAnh.ToTable("DonHangBanAnh");
        donBanAnh.Property(a => a.TenAnh).HasMaxLength(255).IsRequired();
        donBanAnh.Property(a => a.DuongDan).HasMaxLength(1000).IsRequired();
        donBanAnh.HasIndex(a => a.DonHangBanId);
        donBanAnh.IsMultiTenant();

        // --- Sổ kho nội bộ ---
        var khoGd = builder.Entity<KhoGiaoDich>();
        khoGd.ToTable("KhoGiaoDich");
        khoGd.Property(x => x.MaSanPham).HasMaxLength(255).IsRequired();
        khoGd.Property(x => x.MaKho).HasMaxLength(255).IsRequired();
        khoGd.Property(x => x.MaLo).HasMaxLength(255).IsRequired();
        khoGd.Property(x => x.SoLuong).HasPrecision(18, 3);
        khoGd.Property(x => x.ChungTu).HasMaxLength(255);
        khoGd.Property(x => x.MaNccDauVao).HasMaxLength(255);
        khoGd.Property(x => x.GhiChu).HasMaxLength(1000);
        khoGd.HasIndex(x => new { x.MaSanPham, x.MaKho, x.MaLo });
        khoGd.IsMultiTenant();

        // --- Lô sản xuất và các bảng con ---
        var batch = builder.Entity<Batch>();
        batch.ToTable("Batches");
        batch.Property(b => b.MaTraCuu).HasMaxLength(32);
        batch.HasIndex(b => b.MaTraCuu);   // trang tra cứu công khai tìm theo mã này
        batch.Property(b => b.MaSanPham).HasMaxLength(255).IsRequired();
        batch.Property(b => b.MaLo).HasMaxLength(255).IsRequired();
        batch.Property(b => b.TenLo).HasMaxLength(255).IsRequired();
        batch.Property(b => b.DiaChiThuMua).HasMaxLength(2000);
        batch.Property(b => b.MaCoSo).HasMaxLength(255);
        batch.Property(b => b.MaNccDauVao).HasMaxLength(255);
        batch.Property(b => b.GhiChu).HasMaxLength(2000);
        batch.HasMany(b => b.DanhSachKho).WithOne(w => w.Batch!)
             .HasForeignKey(w => w.BatchId).OnDelete(DeleteBehavior.Cascade);
        batch.HasMany(b => b.DanhSachKhau).WithOne(s => s.Batch!)
             .HasForeignKey(s => s.BatchId).OnDelete(DeleteBehavior.Cascade);
        batch.HasMany(b => b.DanhSachFile).WithOne(f => f.Batch!)
             .HasForeignKey(f => f.BatchId).OnDelete(DeleteBehavior.Cascade);
        batch.HasIndex(b => b.MaLo).IsUnique();
        // Màn Lô sản xuất phân trang: lọc tenant + sắp theo ngày nhập giảm dần.
        batch.HasIndex(b => new { b.TenantId, b.NgayNhap });
        batch.IsMultiTenant().AdjustUniqueIndexes();

        var batchKho = builder.Entity<BatchWarehouse>();
        batchKho.ToTable("BatchWarehouses");
        batchKho.Property(w => w.MaKho).HasMaxLength(255).IsRequired();
        batchKho.HasIndex(w => new { w.BatchId, w.MaKho }).IsUnique();
        batchKho.IsMultiTenant().AdjustUniqueIndexes();

        var batchStep = builder.Entity<BatchStep>();
        batchStep.ToTable("BatchSteps");
        batchStep.Property(s => s.MaBuocSx).HasMaxLength(255).IsRequired();
        batchStep.Property(s => s.MaKhau).HasMaxLength(255).IsRequired();
        batchStep.Property(s => s.MaLoNhap).HasMaxLength(255);
        batchStep.Property(s => s.MaLoNguyenLieu).HasMaxLength(255);
        batchStep.Property(s => s.MaLoSanXuat).HasMaxLength(255);
        batchStep.Property(s => s.NguoiThucHienCsv).HasMaxLength(1000);
        batchStep.Property(s => s.DiaChi).HasMaxLength(500);
        batchStep.Property(s => s.TrangThai).HasMaxLength(100);
        batchStep.Property(s => s.MaQrTruyVet).HasMaxLength(255);
        batchStep.Property(s => s.GhiChu).HasMaxLength(1000);
        batchStep.Property(s => s.MaCoSo).HasMaxLength(255);
        batchStep.Property(s => s.MaNccDauVao).HasMaxLength(255);
        batchStep.Ignore(s => s.NguoiThucHien);
        batchStep.HasIndex(s => new { s.BatchId, s.MaBuocSx }).IsUnique();
        batchStep.IsMultiTenant().AdjustUniqueIndexes();

        var batchFile = builder.Entity<BatchFile>();
        batchFile.ToTable("BatchFiles");
        batchFile.Property(f => f.MaFile).HasMaxLength(255).IsRequired();
        batchFile.Property(f => f.TenFile).HasMaxLength(255).IsRequired();
        batchFile.Property(f => f.DuongDan).HasMaxLength(1000).IsRequired();
        batchFile.Property(f => f.Loai).HasMaxLength(100).IsRequired();
        batchFile.Property(f => f.MaKhau).HasMaxLength(255);
        batchFile.Property(f => f.MaBuocSx).HasMaxLength(255);
        batchFile.HasIndex(f => new { f.BatchId, f.MaFile }).IsUnique();
        batchFile.IsMultiTenant().AdjustUniqueIndexes();

        // --- Thực đơn (đặc tả v2.6, dịch vụ 10) ---
        var menu = builder.Entity<Menu>();
        menu.ToTable("Menus");
        menu.Property(m => m.MaThucDon).HasMaxLength(255).IsRequired();
        menu.Property(m => m.TenThucDon).HasMaxLength(255).IsRequired();
        menu.Property(m => m.DanhSachTruongCsv).HasMaxLength(2000);
        menu.Ignore(m => m.DanhSachTruong);
        menu.HasMany(m => m.DanhSachMon).WithOne(i => i.Menu!)
            .HasForeignKey(i => i.MenuId).OnDelete(DeleteBehavior.Cascade);
        menu.HasIndex(m => m.MaThucDon).IsUnique();
        menu.IsMultiTenant().AdjustUniqueIndexes();

        var menuItem = builder.Entity<MenuItem>();
        menuItem.ToTable("MenuItems");
        menuItem.Property(i => i.MaMonAn).HasMaxLength(255).IsRequired();
        menuItem.HasIndex(i => i.MaMonAn);
        menuItem.IsMultiTenant();

        // Trường được phân công: riêng từng cơ sở. TruongId là id của HnC, duy nhất trong một cơ sở.
        var truongHoc = builder.Entity<TruongHocHnC>();
        truongHoc.ToTable("TruongHocHnCs");
        truongHoc.Property(t => t.Ten).HasMaxLength(500).IsRequired();
        truongHoc.HasIndex(t => t.TruongId).IsUnique();
        truongHoc.IsMultiTenant().AdjustUniqueIndexes();

        // --- Món ăn và các bảng con ---
        var dish = builder.Entity<Dish>();
        dish.ToTable("Dishes");
        dish.Property(d => d.MaMonAn).HasMaxLength(255).IsRequired();
        dish.Property(d => d.TenMonAn).HasMaxLength(255).IsRequired();
        dish.Property(d => d.MoTa).HasMaxLength(2000);
        dish.Property(d => d.MaQuyTrinh).HasMaxLength(255);
        dish.HasMany(d => d.DanhSachNguyenLieu).WithOne(i => i.Dish!)
            .HasForeignKey(i => i.DishId).OnDelete(DeleteBehavior.Cascade);
        dish.HasMany(d => d.DanhSachKhau).WithOne(s => s.Dish!)
            .HasForeignKey(s => s.DishId).OnDelete(DeleteBehavior.Cascade);
        dish.HasMany(d => d.DanhSachFile).WithOne(f => f.Dish!)
            .HasForeignKey(f => f.DishId).OnDelete(DeleteBehavior.Cascade);
        dish.HasIndex(d => d.MaMonAn).IsUnique();
        dish.IsMultiTenant().AdjustUniqueIndexes();

        var dishNL = builder.Entity<DishIngredient>();
        dishNL.ToTable("DishIngredients");
        dishNL.Property(i => i.MaNguyenLieu).HasMaxLength(255).IsRequired();
        dishNL.Property(i => i.DinhLuong).HasPrecision(18, 4);
        dishNL.HasIndex(i => new { i.DishId, i.MaNguyenLieu }).IsUnique();
        dishNL.IsMultiTenant().AdjustUniqueIndexes();

        var dishStep = builder.Entity<DishStep>();
        dishStep.ToTable("DishSteps");
        dishStep.Property(s => s.MaKhau).HasMaxLength(255).IsRequired();
        dishStep.Property(s => s.NguoiThucHienCsv).HasMaxLength(1000);
        dishStep.Property(s => s.DiaChi).HasMaxLength(500);
        dishStep.Property(s => s.TrangThai).HasMaxLength(100);
        dishStep.Property(s => s.MaQrTruyVet).HasMaxLength(255);
        dishStep.Property(s => s.GhiChu).HasMaxLength(1000);
        dishStep.Property(s => s.MaCoSo).HasMaxLength(255);
        dishStep.Ignore(s => s.NguoiThucHien);
        dishStep.HasIndex(s => new { s.DishId, s.ThuTu });
        dishStep.IsMultiTenant().AdjustUniqueIndexes();

        var dishFile = builder.Entity<DishFile>();
        dishFile.ToTable("DishFiles");
        dishFile.Property(f => f.MaFile).HasMaxLength(255).IsRequired();
        dishFile.Property(f => f.TenFile).HasMaxLength(255).IsRequired();
        dishFile.Property(f => f.DuongDan).HasMaxLength(1000).IsRequired();
        dishFile.Property(f => f.Loai).HasMaxLength(100).IsRequired();
        dishFile.Property(f => f.MaKhau).HasMaxLength(255);
        dishFile.HasIndex(f => new { f.DishId, f.MaFile }).IsUnique();
        dishFile.IsMultiTenant().AdjustUniqueIndexes();

        // --- Đơn hàng và các bảng con ---
        // --- Refresh token của ứng dụng di động (bảng hạ tầng, không lọc theo tenant) ---
        var refreshToken = builder.Entity<MobileRefreshToken>();
        refreshToken.ToTable("MobileRefreshTokens");
        refreshToken.Property(t => t.UserId).HasMaxLength(450).IsRequired();
        refreshToken.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
        refreshToken.Property(t => t.ThietBi).HasMaxLength(255);
        refreshToken.HasIndex(t => t.TokenHash).IsUnique();
        refreshToken.HasIndex(t => t.UserId);

        // --- Token thiết bị (FCM) cho thông báo đẩy - bảng hạ tầng, không lọc theo tenant ---
        var pushToken = builder.Entity<PushDeviceToken>();
        pushToken.ToTable("PushDeviceTokens");
        pushToken.Property(t => t.UserId).HasMaxLength(450).IsRequired();
        pushToken.Property(t => t.Token).HasMaxLength(500).IsRequired();
        pushToken.Property(t => t.ThietBi).HasMaxLength(255);
        pushToken.HasIndex(t => t.Token).IsUnique();
        pushToken.HasIndex(t => t.UserId);

        // --- Đơn hàng nhận về (chiều kéo từ HnC) ---
        // KHÔNG gọi IsMultiTenant(): job nền ghi không có tenant context nên TenantId
        // được gán tường minh; đọc phải lọc tường minh theo TenantId của cơ sở hiện hành.
        var dhNhan = builder.Entity<DonHangNhan>();
        dhNhan.ToTable("DonHangNhan");
        dhNhan.Property(d => d.TenantId).HasMaxLength(64).IsRequired();
        dhNhan.Property(d => d.MaDonHang).HasMaxLength(255).IsRequired();
        dhNhan.Property(d => d.TenTruong).HasMaxLength(500);
        dhNhan.Property(d => d.TrangThai).HasMaxLength(50);
        dhNhan.Property(d => d.MaNguoiGiao).HasMaxLength(255);
        dhNhan.Property(d => d.TenNguoiGiao).HasMaxLength(255);
        dhNhan.Property(d => d.SdtNguoiGiao).HasMaxLength(30);
        dhNhan.Property(d => d.PhuongTienGiao).HasMaxLength(100);
        dhNhan.Property(d => d.BienSoXe).HasMaxLength(50);
        dhNhan.Property(d => d.DiaChiGiao).HasMaxLength(1000);
        dhNhan.Property(d => d.DiemTruong).HasMaxLength(255);
        dhNhan.Property(d => d.KhoXuat).HasMaxLength(1000);
        dhNhan.Property(d => d.LoaiDon).HasMaxLength(100);
        dhNhan.Property(d => d.GhiChu).HasMaxLength(2000);
        dhNhan.Property(d => d.LinkTruyXuat).HasMaxLength(1000);
        dhNhan.HasMany(d => d.Dong).WithOne(l => l.DonHangNhan!)
              .HasForeignKey(l => l.DonHangNhanId).OnDelete(DeleteBehavior.Cascade);
        dhNhan.HasIndex(d => new { d.TenantId, d.MaDonHang }).IsUnique();
        // Màn Đơn hàng từ trường phân trang: lọc tenant + sắp theo ngày giao giảm dần.
        dhNhan.HasIndex(d => new { d.TenantId, d.NgayGiao });

        var dhNhanDong = builder.Entity<DonHangNhanDong>();
        dhNhanDong.ToTable("DonHangNhanDong");
        dhNhanDong.Property(l => l.TenantId).HasMaxLength(64).IsRequired();
        dhNhanDong.Property(l => l.MaSanPham).HasMaxLength(255).IsRequired();
        dhNhanDong.Property(l => l.TenSanPham).HasMaxLength(500);
        dhNhanDong.Property(l => l.SoLuong).HasPrecision(18, 3);
        dhNhanDong.Property(l => l.MaTruyVet).HasMaxLength(255);
        dhNhanDong.Property(l => l.MaThucDon).HasMaxLength(255);
        dhNhanDong.Property(l => l.DonViTinh).HasMaxLength(50);
        dhNhanDong.Property(l => l.FileUrl).HasMaxLength(1000);
        dhNhanDong.HasMany(l => l.PhanBo).WithOne(p => p.DonHangNhanDong!)
                  .HasForeignKey(p => p.DonHangNhanDongId).OnDelete(DeleteBehavior.Cascade);
        dhNhanDong.HasIndex(l => l.DonHangNhanId);

        var dhPhanBo = builder.Entity<DonHangNhanPhanBo>();
        dhPhanBo.ToTable("DonHangNhanPhanBo");
        dhPhanBo.Property(p => p.TenantId).HasMaxLength(64).IsRequired();
        dhPhanBo.Property(p => p.MaThucPhamNcc).HasMaxLength(255);
        dhPhanBo.Property(p => p.MaLo).HasMaxLength(255);
        dhPhanBo.Property(p => p.MaKho).HasMaxLength(255);
        dhPhanBo.Property(p => p.MaPhieuXuat).HasMaxLength(255);
        dhPhanBo.Property(p => p.TenLo).HasMaxLength(500);
        dhPhanBo.Property(p => p.TenKho).HasMaxLength(500);
        dhPhanBo.Property(p => p.SoLuong).HasPrecision(18, 3);
        dhPhanBo.HasIndex(p => p.DonHangNhanDongId);

        // Danh mục chuẩn của HanoiCheck: dùng chung, KHÔNG gọi IsMultiTenant().
        // Danh mục đơn vị tính HnC (dùng chung, không theo tenant). Id = id của HnC, không tự tăng.
        var donViTinh = builder.Entity<DonViTinhHnC>();
        donViTinh.ToTable("DonViTinhHnCs");
        donViTinh.Property(d => d.Id).ValueGeneratedNever();
        donViTinh.Property(d => d.Ten).HasMaxLength(255).IsRequired();

        // Danh mục bữa ăn HnC (dùng chung, không theo tenant). Id = id của HnC, không tự tăng.
        var buaAn = builder.Entity<BuaAnHnC>();
        buaAn.ToTable("BuaAnHnCs");
        buaAn.Property(d => d.Id).ValueGeneratedNever();
        buaAn.Property(d => d.Ten).HasMaxLength(255).IsRequired();

        // Danh mục nhóm tuổi HnC (dùng chung, không theo tenant). Id = id của HnC, không tự tăng.
        var nhomTuoi = builder.Entity<NhomTuoiHnC>();
        nhomTuoi.ToTable("NhomTuoiHnCs");
        nhomTuoi.Property(d => d.Id).ValueGeneratedNever();
        nhomTuoi.Property(d => d.Ten).HasMaxLength(255).IsRequired();

        var standardFood = builder.Entity<StandardFoodCategory>();
        standardFood.ToTable("StandardFoodCategories");
        standardFood.Property(c => c.Code).HasMaxLength(100).IsRequired();
        standardFood.Property(c => c.Name).HasMaxLength(255).IsRequired();
        standardFood.Property(c => c.MeasureName).HasMaxLength(100);
        standardFood.HasIndex(c => c.Code).IsUnique();

        // Chỉ mục PHỦ cho câu "lấy toàn bộ danh mục, sắp theo tên" (DanhMucChuanService.LayTatCaAsync).
        // Bảng này hơn 5.000 dòng; không có chỉ mục thì SQL phải tự sắp xếp, và trên máy chủ production
        // riêng bước sắp xếp đó đo được 25 GIÂY (cùng câu lệnh bỏ ORDER BY chỉ mất 0,3 giây) - đủ làm
        // ba màn Quy trình / Thực phẩm / NCC đầu vào treo hàng chục giây. Có chỉ mục theo Name kèm sẵn
        // các cột còn lại thì SQL đọc thẳng theo thứ tự, không còn bước sắp xếp nào.
        standardFood.HasIndex(c => c.Name)
            .IncludeProperties(c => new { c.Code, c.MeasureName, c.CapNhatLucUtc });

        // ---------- Biểu mẫu kiểm soát (GMP/ISO) - hồ sơ nội bộ, không đồng bộ HanoiCheck ----------
        var bieuMau = builder.Entity<BieuMau>();
        bieuMau.ToTable("BieuMau");
        bieuMau.Property(b => b.MaHieu).HasMaxLength(100).IsRequired();
        bieuMau.Property(b => b.Ten).HasMaxLength(255).IsRequired();
        bieuMau.Property(b => b.TanSuat).HasMaxLength(255);
        bieuMau.Property(b => b.NhomQuyen).HasMaxLength(255).IsRequired();
        bieuMau.Property(b => b.GhiChuChan).HasMaxLength(2000);
        bieuMau.Property(b => b.LanBanHanh).HasMaxLength(20);
        // Mặc định true: bản ghi cũ (seed trước đây) hiểu là 1 phiếu/ngày.
        bieuMau.Property(b => b.MotPhieuMoiNgay).HasDefaultValue(true);
        bieuMau.Property(b => b.DayVaoKho).HasDefaultValue(false);
        bieuMau.HasMany(b => b.Truong).WithOne(t => t.BieuMau!)
               .HasForeignKey(t => t.BieuMauId).OnDelete(DeleteBehavior.Cascade);
        bieuMau.HasMany(b => b.HangMuc).WithOne(h => h.BieuMau!)
               .HasForeignKey(h => h.BieuMauId).OnDelete(DeleteBehavior.Cascade);
        bieuMau.HasIndex(b => b.MaHieu).IsUnique();
        bieuMau.IsMultiTenant().AdjustUniqueIndexes();

        var caiDatIn = builder.Entity<CaiDatInBieuMau>();
        caiDatIn.ToTable("CaiDatInBieuMau");
        caiDatIn.Property(c => c.TenCongTy).HasMaxLength(255);
        caiDatIn.Property(c => c.DiaChi).HasMaxLength(500);
        caiDatIn.Property(c => c.LogoDuongDan).HasMaxLength(1000);
        caiDatIn.IsMultiTenant();

        var phanQuyenBm = builder.Entity<PhanQuyenBieuMau>();
        phanQuyenBm.ToTable("PhanQuyenBieuMau");
        phanQuyenBm.Property(p => p.BieuMauIdsCsv).HasMaxLength(2000);
        phanQuyenBm.Ignore(p => p.BieuMauIds);
        phanQuyenBm.HasIndex(p => p.NhanSuId).IsUnique();
        phanQuyenBm.IsMultiTenant().AdjustUniqueIndexes();

        var truong = builder.Entity<TruongBieuMau>();
        truong.ToTable("TruongBieuMau");
        truong.Property(t => t.Ten).HasMaxLength(255).IsRequired();
        truong.Property(t => t.Ma).HasMaxLength(100).IsRequired();
        truong.Property(t => t.DonVi).HasMaxLength(50);
        truong.Property(t => t.GiaTriChuan).HasMaxLength(255);
        truong.Property(t => t.TuyChonCsv).HasMaxLength(1000);
        truong.Property(t => t.Nhom).HasMaxLength(255);
        truong.HasIndex(t => t.BieuMauId);
        truong.IsMultiTenant();

        var hangMuc = builder.Entity<HangMucBieuMau>();
        hangMuc.ToTable("HangMucBieuMau");
        hangMuc.Property(h => h.Ten).HasMaxLength(500).IsRequired();
        hangMuc.Property(h => h.DienGiai).HasMaxLength(2000);
        hangMuc.Property(h => h.TanSuat).HasMaxLength(255);
        hangMuc.HasIndex(h => h.BieuMauId);
        hangMuc.IsMultiTenant();

        var phieu = builder.Entity<PhieuGhiNhan>();
        phieu.ToTable("PhieuGhiNhan");
        phieu.Property(p => p.GiaTriDauJson).IsRequired();
        phieu.Property(p => p.NguoiLap).HasMaxLength(100);
        phieu.Property(p => p.NguoiLapUserId).HasMaxLength(450);
        phieu.Property(p => p.TenNguoiLap).HasMaxLength(255);
        phieu.Property(p => p.TenNguoiCapNhat).HasMaxLength(255);
        phieu.Property(p => p.ChuKyAnh).HasMaxLength(1000);
        phieu.Property(p => p.TenNguoiKy).HasMaxLength(255);
        phieu.Property(p => p.NguoiKyUserId).HasMaxLength(450);
        phieu.Property(p => p.MaBamNoiDung).HasMaxLength(64);
        phieu.Property(p => p.ChuKyMayChu).HasMaxLength(100);
        phieu.Property(p => p.MaTraCuu).HasMaxLength(32);
        phieu.HasIndex(p => p.MaTraCuu);
        phieu.Property(p => p.NguoiThamTra).HasMaxLength(100);
        phieu.Property(p => p.GhiChu).HasMaxLength(2000);
        phieu.HasMany(p => p.Dong).WithOne(d => d.PhieuGhiNhan!)
             .HasForeignKey(d => d.PhieuGhiNhanId).OnDelete(DeleteBehavior.Cascade);
        phieu.HasIndex(p => new { p.BieuMauId, p.Ngay });
        phieu.IsMultiTenant();

        var dong = builder.Entity<DongGhiNhan>();
        dong.ToTable("DongGhiNhan");
        dong.Property(d => d.GiaTriJson).IsRequired();
        dong.Property(d => d.GhiChu).HasMaxLength(2000);
        dong.HasIndex(d => d.PhieuGhiNhanId);
        dong.IsMultiTenant();

        // Cột thời gian tên *Utc lưu giờ UTC: đọc ra gắn Kind=Utc để API trả JSON có "Z" (app di động quy đổi đúng
        // sang giờ Việt Nam). Chỉ đổi cách ĐỌC, không đổi dữ liệu hay cấu trúc bảng.
        var docLaUtc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        foreach (var thuocTinh in builder.Model.GetEntityTypes().SelectMany(e => e.GetProperties())
                     .Where(p => p.Name.EndsWith("Utc", StringComparison.Ordinal)
                                 && (p.ClrType == typeof(DateTime) || p.ClrType == typeof(DateTime?))))
        {
            thuocTinh.SetValueConverter(docLaUtc);
        }

        // Áp dụng cấu hình multi-tenant cho các entity đã đánh dấu .IsMultiTenant().
        builder.ConfigureMultiTenant();
    }
}
