using HCP.Domain;
using HCP.Domain.Entities.Business;
using HCP.Infrastructure.HanoiCheck.Mapping;
using HCP.Infrastructure.Persistence;
using HCP.Infrastructure.Services.BanHang;
using HCP.Infrastructure.Services.MaTuSinh;
using HCP.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;

namespace HCP.Infrastructure.Services.DanhMuc;

/// <summary>
/// Quản lý Lô sản xuất của cơ sở đang đăng nhập (gồm kho chứa, các khâu, file minh chứng).
/// Đồng bộ sang HanoiCheck qua POST /supplier/batches/merge.
/// </summary>
public class LoSanXuatService : ILoSanXuatService
{
    /// <summary>danh_sach_nguoi_thuc_hien tối đa 20 mã theo đặc tả.</summary>
    private const int MaxNguoiThucHien = 20;

    /// <summary>Album ảnh chung của lô: 1-10 ảnh (đặc tả v2.7 nới từ 1-3 của v2.2).</summary>
    public const int SoAnhLoToiDa = 10;

    /// <summary>Tệp minh chứng mỗi khâu: tối đa 10 (đặc tả v2.7 nới từ 3 của v2.2; món ăn vẫn 3).</summary>
    public const int SoTepMoiKhauToiDa = 10;

    private readonly AppDbContext _db;
    private readonly ISyncOutboxWriter _outbox;
    private readonly IMaTuSinhService _maTuSinh;

    public LoSanXuatService(AppDbContext db, ISyncOutboxWriter outbox, IMaTuSinhService maTuSinh)
    {
        _db = db;
        _outbox = outbox;
        _maTuSinh = maTuSinh;
    }

    // AsSplitQuery(): 3 collection cùng lúc - gộp 1 câu JOIN sẽ nhân dòng theo tích số, tách câu truy
    // vấn cho rẻ hơn (khớp cảnh báo MultipleCollectionInclude của EF Core).
    private IQueryable<Batch> QueryDayDu() => _db.Batches
        .Include(b => b.DanhSachKho)
        .Include(b => b.DanhSachKhau)
        .Include(b => b.DanhSachFile)
        .AsSplitQuery();

    public async Task<IReadOnlyList<Batch>> LayTatCaAsync(CancellationToken ct = default) =>
        await QueryDayDu().AsNoTracking().OrderByDescending(b => b.NgayNhap).ThenBy(b => b.MaLo).ToListAsync(ct);

    public async Task<(IReadOnlyList<Batch> Trang, int TongSo)> LayTrangAsync(int trang, int soDong, CancellationToken ct = default)
    {
        // Batch có global query filter theo tenant -> _db.Batches đã tự lọc cơ sở hiện hành.
        var tongSo = await _db.Batches.CountAsync(ct);
        var (t, n) = (Math.Max(1, trang), Math.Clamp(soDong, 1, 100));
        var trangDl = await QueryDayDu().AsNoTracking()
            .OrderByDescending(b => b.NgayNhap).ThenBy(b => b.MaLo)
            .Skip((t - 1) * n).Take(n).ToListAsync(ct);
        return (trangDl, tongSo);
    }

    public Task<Batch?> LayTheoIdAsync(int id, CancellationToken ct = default) =>
        QueryDayDu().FirstOrDefaultAsync(b => b.Id == id, ct);

    /// <inheritdoc />
    /// <remarks>AsNoTrackingWithIdentityResolution (không phải AsNoTracking trơn) vì QueryDayDu dùng
    /// AsSplitQuery: tách nhiều câu mà không có identity resolution thì các bảng con dễ bị nhân bản.</remarks>
    public Task<Batch?> LayDeSuaAsync(int id, CancellationToken ct = default) =>
        QueryDayDu().AsNoTrackingWithIdentityResolution().FirstOrDefaultAsync(b => b.Id == id, ct);

    public async Task<KetQuaThaoTac> ThemAsync(Batch entity, CancellationToken ct = default)
    {
        var loi = await KiemTraAsync(entity, ct);
        if (loi is not null) return KetQuaThaoTac.Loi(loi);

        ChuanHoa(entity);

        // Mã lô LO-yyyyMMdd-001 theo ngày sản xuất (chưa có thì ngày nhập) - chung dãy với lô trong lệnh SX.
        var ngay = entity.NgaySanXuat ?? (entity.NgayNhap == default ? null : entity.NgayNhap);
        entity.MaLo = await _maTuSinh.SinhAsync(LoaiMaTuSinh.LoSanXuat, ngay, ct);

        _db.Batches.Add(entity);
        await _db.SaveChangesAsync(ct);

        var dongBo = await _outbox.GuiAsync(entity, ct);

        return KetQuaThaoTac.Ok($"Đã thêm lô \"{entity.TenLo}\" (mã {entity.MaLo}).").KemGhiChu(dongBo);
    }

    public async Task<KetQuaThaoTac> CapNhatAsync(Batch entity, CancellationToken ct = default)
    {
        var hienTai = await LayTheoIdAsync(entity.Id, ct);
        if (hienTai is null) return KetQuaThaoTac.Loi("Không tìm thấy lô cần sửa.");

        // Mã lô KHÔNG sửa được: là khoá đối chiếu với HanoiCheck và được sổ kho/đơn hàng tham chiếu.
        var loi = await KiemTraAsync(entity, ct);
        if (loi is not null) return KetQuaThaoTac.Loi(loi);

        // v2.7.1 (DV8 a): lô đã xuất cho đơn "Đang giao"/"Đã giao hàng" mà trường chưa xác nhận thì KHÔNG được
        // đổi ma_san_pham, cũng không được bỏ kho đã xuất hàng khỏi danh_sach_kho. Ngày sản xuất, hạn sử dụng,
        // NCC đầu vào, khâu, ảnh… vẫn sửa bình thường.
        var loiKhoa = await KiemTraKhoaDangGiaoAsync(hienTai, entity, ct);
        if (loiKhoa is not null) return KetQuaThaoTac.Loi(loiKhoa);

        ChuanHoa(entity);

        hienTai.MaSanPham = entity.MaSanPham;
        hienTai.TenLo = entity.TenLo;
        hienTai.NgayNhap = entity.NgayNhap;
        hienTai.NgaySanXuat = entity.NgaySanXuat;
        hienTai.HanSuDung = entity.HanSuDung;
        hienTai.DiaChiThuMua = entity.DiaChiThuMua;
        hienTai.MaCoSo = entity.MaCoSo;
        hienTai.MaNccDauVao = entity.MaNccDauVao;
        hienTai.GhiChu = entity.GhiChu;
        hienTai.DongBoHnC = entity.DongBoHnC;
        hienTai.UpdatedAtUtc = DateTime.UtcNow;

        // Thay toàn bộ các bảng con: đơn giản và tránh sai lệch khi vừa thêm vừa xoá.
        _db.BatchWarehouses.RemoveRange(hienTai.DanhSachKho);
        _db.BatchSteps.RemoveRange(hienTai.DanhSachKhau);
        _db.BatchFiles.RemoveRange(hienTai.DanhSachFile);

        hienTai.DanhSachKho = entity.DanhSachKho.Select(w => new BatchWarehouse { MaKho = w.MaKho }).ToList();
        hienTai.DanhSachKhau = entity.DanhSachKhau.Select(SaoChepKhau).ToList();
        hienTai.DanhSachFile = entity.DanhSachFile.Select(SaoChepFile).ToList();

        await _db.SaveChangesAsync(ct);

        var dongBo = await _outbox.GuiAsync(hienTai, ct);

        return KetQuaThaoTac.Ok($"Đã cập nhật lô \"{hienTai.TenLo}\".").KemGhiChu(dongBo);
    }

    public async Task<KetQuaThaoTac> XoaAsync(int id, CancellationToken ct = default)
    {
        var lo = await _db.Batches.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (lo is null) return KetQuaThaoTac.Loi("Không tìm thấy lô cần xoá.");

        // v2.7.1 (Phần IV mục 2.c): không xoá lô đang là nguồn hàng của đơn chưa được trường xác nhận -
        // xoá rồi thì đơn mất nguồn hàng và HnC từ chối cả lúc chuyển trạng thái lẫn lúc trường tiếp nhận.
        if (await KhoaDonDangGiao.DonKhoaLoAsync(_db, lo.MaLo, ct) is { } maDonKhoa)
            return KetQuaThaoTac.Loi(KhoaDonDangGiao.ThongBao($"Lô \"{lo.MaLo}\"", maDonKhoa, "xoá"));

        _db.Batches.Remove(lo); // các bảng con xoá theo cascade.
        await _db.SaveChangesAsync(ct);

        return KetQuaThaoTac.Ok($"Đã xoá lô \"{lo.TenLo}\".");
    }

    /// <summary>
    /// v2.7.1 (DV8 a): phần bị khoá khi lô đang là nguồn hàng của đơn chưa được trường xác nhận.
    /// Trả null nếu không vi phạm.
    /// </summary>
    private async Task<string?> KiemTraKhoaDangGiaoAsync(Batch hienTai, Batch moi, CancellationToken ct)
    {
        if (!string.Equals(hienTai.MaSanPham?.Trim(), moi.MaSanPham?.Trim(), StringComparison.Ordinal)
            && await KhoaDonDangGiao.DonKhoaLoAsync(_db, hienTai.MaLo, ct) is { } maDonSp)
        {
            return KhoaDonDangGiao.ThongBao($"Lô \"{hienTai.MaLo}\"", maDonSp, "đổi thực phẩm");
        }

        var khoMoi = moi.DanhSachKho.Select(k => k.MaKho?.Trim() ?? "")
            .Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        var khoBiBo = hienTai.DanhSachKho.Select(k => k.MaKho?.Trim() ?? "")
            .Where(k => k.Length > 0 && !khoMoi.Contains(k)).Distinct(StringComparer.Ordinal).ToList();

        foreach (var kho in khoBiBo)
        {
            if (await KhoaDonDangGiao.DonKhoaLoAsync(_db, hienTai.MaLo, ct, kho) is { } maDonKho)
                return KhoaDonDangGiao.ThongBao($"Lô \"{hienTai.MaLo}\"", maDonKho,
                                                $"bỏ kho \"{kho}\" khỏi danh sách kho (đơn đã xuất hàng từ kho này)");
        }

        return null;
    }

    /// <summary>
    /// Kiểm tra ràng buộc để không bị HanoiCheck trả 422: thực phẩm/kho/khâu phải tồn tại,
    /// lô thuộc ít nhất một kho, mã bước không trùng, số người thực hiện ≤ 20.
    /// </summary>
    private async Task<string?> KiemTraAsync(Batch b, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(b.MaSanPham))
            return "Vui lòng chọn thực phẩm của lô.";
        if (string.IsNullOrWhiteSpace(b.TenLo))
            return "Vui lòng nhập tên lô.";

        if (!await _db.Products.AnyAsync(p => p.MaSanPham == b.MaSanPham, ct))
            return $"Thực phẩm \"{b.MaSanPham}\" không có trong danh mục.";

        var khoHopLe = b.DanhSachKho.Select(w => w.MaKho.Trim())
            .Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();
        if (khoHopLe.Count == 0)
            return "Lô phải thuộc ít nhất một kho.";

        var khoTonTai = await _db.Warehouses.Select(w => w.MaKho).ToListAsync(ct);
        var khoSai = khoHopLe.Except(khoTonTai).ToList();
        if (khoSai.Count > 0)
            return "Mã kho không có trong danh mục: " + string.Join(", ", khoSai);

        // Các khâu: mã bước duy nhất trong lô, mã khâu phải tồn tại, ≤20 người thực hiện.
        var maBuoc = b.DanhSachKhau.Select(s => s.MaBuocSx.Trim()).ToList();
        var buocTrung = maBuoc.GroupBy(m => m).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (buocTrung.Count > 0)
            return "Mã bước sản xuất bị lặp: " + string.Join(", ", buocTrung);

        if (b.DanhSachKhau.Count > 0)
        {
            var khauTonTai = await _db.ProductionSteps.Select(s => s.MaKhau).ToListAsync(ct);
            foreach (var khau in b.DanhSachKhau)
            {
                if (string.IsNullOrWhiteSpace(khau.MaBuocSx))
                    return "Mỗi khâu phải có mã bước sản xuất.";
                if (!khauTonTai.Contains(khau.MaKhau.Trim()))
                    return $"Mã khâu \"{khau.MaKhau}\" không có trong danh mục khâu.";
                if (khau.ThuTu is < 0 or > 99999)
                    return "Thứ tự bước phải trong khoảng 0–99999.";
                if (khau.NguoiThucHien.Count > MaxNguoiThucHien)
                    return $"Mỗi khâu chỉ được tối đa {MaxNguoiThucHien} người thực hiện.";
            }
        }

        // File theo đặc tả HanoiCheck v2.2:
        //  - File KHÔNG gắn bước SX = ảnh chung của lô (album): bắt buộc 1-3 ảnh, đuôi ảnh, không Google Drive.
        //  - File có mã bước SX = tệp minh chứng của đúng khâu đó: ảnh/PDF/Word/Google Drive, tối đa 3 tệp/khâu.
        // Các quy định file của HanoiCheck chỉ áp khi lô này thật sự gửi HanoiCheck (công tắc tổng bật + tick đồng bộ).
        var apHnC = b.DongBoHnC && await _outbox.DangBatAsync(ct);
        var maBuocCuaLo = b.DanhSachKhau.Select(s => s.MaBuocSx.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var f in b.DanhSachFile)
        {
            if (string.IsNullOrWhiteSpace(f.MaFile) || string.IsNullOrWhiteSpace(f.TenFile)
                || string.IsNullOrWhiteSpace(f.DuongDan) || string.IsNullOrWhiteSpace(f.Loai))
            {
                return "Mỗi file phải có đủ mã file, tên, đường dẫn và loại.";
            }

            if (!apHnC) continue;

            if (HnCPayloadMapper.LaAnhLo(f))
            {
                if (!HnCPayloadMapper.LaDuongDanAnhLo(f.DuongDan))
                    return $"File \"{f.TenFile}\": ảnh chung của lô phải là đường dẫn ảnh (.jpg, .jpeg, .png, .gif, "
                           + ".webp), không dùng Google Drive. Tệp minh chứng khác thì chọn Mã bước SX.";
            }
            else
            {
                if (!maBuocCuaLo.Contains(f.MaBuocSx!.Trim()))
                    return $"File \"{f.TenFile}\": mã bước SX \"{f.MaBuocSx}\" không có trong các khâu của lô.";
                if (!HnCPayloadMapper.LaDuongDanTepKhau(f.DuongDan))
                    return $"File \"{f.TenFile}\": tệp minh chứng phải là đường dẫn ảnh hoặc PDF (.jpg, .jpeg, .png, "
                           + ".gif, .webp, .pdf). HanoiCheck không còn nhận Word và Google Drive.";
            }
        }

        if (!apHnC) return null;

        // === v2.7 (dịch vụ 8): các ràng buộc BẮT BUỘC khi lô đồng bộ HanoiCheck - thiếu thì HnC trả 422 ===
        // v2.7.1 NỚI: ngày sản xuất / hạn sử dụng chỉ bắt buộc khi DANH MỤC THỰC PHẨM CHUẨN của thực phẩm
        // yêu cầu (cờ required_manufacturing_date / required_expiry_date). Thực phẩm chưa gắn danh mục thì
        // VẪN bắt buộc cả hai. Có nhập thì vẫn kiểm định dạng/logic như cũ.
        var (batBuocNsx, batBuocHsd) = await BatBuocNgayThangAsync(b.MaSanPham.Trim(), ct);

        if (b.NgaySanXuat is null && batBuocNsx)
            return "Lô đồng bộ HanoiCheck phải có ngày sản xuất (danh mục thực phẩm chuẩn của thực phẩm này yêu cầu).";
        if (b.NgaySanXuat > GioVietNam.HomNay)
            return "Ngày sản xuất không được sau ngày hôm nay.";
        if (b.HanSuDung is null && batBuocHsd)
            return "Lô đồng bộ HanoiCheck phải có hạn sử dụng (danh mục thực phẩm chuẩn của thực phẩm này yêu cầu).";
        if (b.HanSuDung is not null && b.NgaySanXuat is not null && b.HanSuDung < b.NgaySanXuat)
            return "Hạn sử dụng không được trước ngày sản xuất.";

        // Phải có ít nhất một trong địa chỉ thu mua hoặc nhà cung ứng đầu vào.
        if (string.IsNullOrWhiteSpace(b.DiaChiThuMua) && string.IsNullOrWhiteSpace(b.MaNccDauVao))
            return "Lô phải có địa chỉ thu mua hoặc nhà cung ứng đầu vào (đặc tả v2.7 bắt buộc một trong hai).";

        // Thực phẩm của lô phải đã gán quy trình mẫu có ít nhất 1 khâu.
        var maQtSp = (await _db.Products.AsNoTracking().Where(p => p.MaSanPham == b.MaSanPham.Trim())
            .Select(p => p.MaQuyTrinh).FirstOrDefaultAsync(ct))?.Trim();
        if (string.IsNullOrWhiteSpace(maQtSp))
            return $"Thực phẩm \"{b.MaSanPham}\" chưa gán quy trình sản xuất - HanoiCheck yêu cầu thực phẩm của lô "
                   + "có quy trình mẫu (≥1 khâu). Gán quy trình cho thực phẩm trước khi đồng bộ lô.";
        var soKhauQt = await _db.ProductionProcesses.AsNoTracking()
            .Where(q => q.MaQuyTrinh == maQtSp).Select(q => q.DanhSachKhau.Count).FirstOrDefaultAsync(ct);
        if (soKhauQt == 0)
            return $"Quy trình \"{maQtSp}\" của thực phẩm chưa có khâu nào - HanoiCheck yêu cầu quy trình mẫu có ít nhất 1 khâu.";

        // HanoiCheck thực tế chặn (422 "Nhà cung cấp phụ không cung ứng danh mục của thực phẩm", dù tài liệu v2.2 ghi
        // "không kiểm tra"): nhom_thuc_pham của NCC đầu vào của lô phải chứa ma_loai_sp của thực phẩm. v2.7 thêm: NCC
        // phải có hợp đồng hiện hành còn hạn.
        if (!string.IsNullOrWhiteSpace(b.MaNccDauVao))
        {
            var maNcc = b.MaNccDauVao.Trim();
            var maSp = b.MaSanPham.Trim();
            var ncc = await _db.SubSuppliers.AsNoTracking().Include(s => s.NhomThucPham)
                .FirstOrDefaultAsync(s => s.MaNccDauVao == maNcc, ct);
            var maLoai = (await _db.Products.Where(p => p.MaSanPham == maSp)
                .Select(p => p.MaLoaiSp).FirstOrDefaultAsync(ct))?.Trim();

            // v2.7: NCC đầu vào phải tồn tại, có hợp đồng và hợp đồng còn hạn.
            if (ncc is null)
                return $"Nhà cung ứng đầu vào \"{maNcc}\" không có trong danh mục nhà cung ứng phụ.";
            if (!ncc.CoHopDong)
                return $"Nhà cung ứng \"{ncc.Ten}\" ({maNcc}) chưa có hợp đồng - HanoiCheck không nhận lô dùng NCC "
                       + "chưa có hợp đồng. Bổ sung hợp đồng cho nhà cung ứng hoặc bỏ trống NCC đầu vào của lô.";
            if (ncc.HopDongNgayHetHan is { } hetHan && hetHan < GioVietNam.HomNay)
                return $"Nhà cung ứng \"{ncc.Ten}\" ({maNcc}) có hợp đồng đã hết hạn ({hetHan:dd/MM/yyyy}) - HanoiCheck "
                       + "không nhận. Cập nhật hợp đồng còn hạn hoặc bỏ trống NCC đầu vào của lô.";

            if (!string.IsNullOrWhiteSpace(maLoai)
                && !ncc.NhomThucPham.Any(g => g.MaNhom.Trim() == maLoai))
            {
                var idLoai = int.TryParse(maLoai, out var id) ? id : -1;
                var tenLoai = await _db.StandardFoodCategories.AsNoTracking()
                    .Where(c => c.Id == idLoai || c.Code == maLoai).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? maLoai;
                return $"Nhà cung ứng \"{ncc.Ten}\" ({maNcc}) chưa khai cung ứng danh mục \"{tenLoai}\" của thực phẩm "
                       + $"{maSp} - HanoiCheck sẽ từ chối lô. Bổ sung danh mục này vào nhóm thực phẩm của nhà cung ứng "
                       + "(và để NCC đồng bộ xong), hoặc bỏ trống Nhà cung ứng đầu vào của lô.";
            }
        }

        var soAnhLo = b.DanhSachFile.Count(HnCPayloadMapper.LaAnhLo);
        if (soAnhLo is < 1 or > SoAnhLoToiDa)
            return $"Lô phải có từ 1 đến {SoAnhLoToiDa} ảnh chung (đang có {soAnhLo}) - HanoiCheck bắt buộc album ảnh "
                   + "của lô. Ảnh chung là file để trống Mã bước SX.";

        var buocNhieuTep = b.DanhSachFile.Where(f => !HnCPayloadMapper.LaAnhLo(f))
            .GroupBy(f => f.MaBuocSx!.Trim()).FirstOrDefault(g => g.Count() > SoTepMoiKhauToiDa);
        if (buocNhieuTep is not null)
            return $"Bước \"{buocNhieuTep.Key}\" có {buocNhieuTep.Count()} tệp, tối đa {SoTepMoiKhauToiDa} tệp mỗi khâu.";

        return null;
    }

    private static void ChuanHoa(Batch b)
    {
        b.MaSanPham = b.MaSanPham.Trim();
        b.TenLo = b.TenLo.Trim();
        b.DiaChiThuMua = b.DiaChiThuMua?.Trim();
        b.MaCoSo = b.MaCoSo?.Trim();
        b.MaNccDauVao = b.MaNccDauVao?.Trim();
        b.GhiChu = b.GhiChu?.Trim();
    }

    private static BatchStep SaoChepKhau(BatchStep s) => new()
    {
        MaBuocSx = s.MaBuocSx.Trim(),
        MaKhau = s.MaKhau.Trim(),
        ThuTu = s.ThuTu,
        MaLoNhap = s.MaLoNhap,
        MaLoNguyenLieu = s.MaLoNguyenLieu,
        MaLoSanXuat = s.MaLoSanXuat,
        ThoiGian = s.ThoiGian,
        NguoiThucHienCsv = s.NguoiThucHienCsv,
        DiaChi = s.DiaChi,
        TrangThai = s.TrangThai,
        MaQrTruyVet = s.MaQrTruyVet,
        GhiChu = s.GhiChu,
        MaCoSo = s.MaCoSo,
        MaNccDauVao = s.MaNccDauVao
    };

    /// <summary>
    /// v2.7.1: lô của thực phẩm này có bắt buộc ngày sản xuất / hạn sử dụng không. Quy tắc:
    /// thực phẩm CHƯA gắn danh mục thực phẩm chuẩn (ma_loai_sp trống) thì bắt buộc cả hai; đã gắn thì
    /// theo cờ của danh mục đó. Danh mục không tra được (chưa tải về) cũng coi là bắt buộc cho an toàn.
    /// </summary>
    public static async Task<(bool Nsx, bool Hsd)> BatBuocNgayThangAsync(
        AppDbContext db, string maSanPham, CancellationToken ct)
    {
        var maLoai = (await db.Products.AsNoTracking().Where(p => p.MaSanPham == maSanPham)
            .Select(p => p.MaLoaiSp).FirstOrDefaultAsync(ct))?.Trim();
        if (string.IsNullOrWhiteSpace(maLoai)) return (true, true);

        var dm = await db.StandardFoodCategories.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Code == maLoai, ct);
        return dm is null ? (true, true) : (dm.BatBuocNgaySanXuat, dm.BatBuocHanSuDung);
    }

    /// <summary>Riêng cờ hạn sử dụng - dùng ở chỗ hoàn thành lệnh sản xuất (lô sinh tự động).</summary>
    public static async Task<bool> BatBuocHanSuDungAsync(AppDbContext db, string maSanPham, CancellationToken ct) =>
        (await BatBuocNgayThangAsync(db, maSanPham.Trim(), ct)).Hsd;

    private Task<(bool Nsx, bool Hsd)> BatBuocNgayThangAsync(string maSanPham, CancellationToken ct) =>
        BatBuocNgayThangAsync(_db, maSanPham, ct);

    private static BatchFile SaoChepFile(BatchFile f) => new()
    {
        MaFile = f.MaFile.Trim(),
        TenFile = f.TenFile.Trim(),
        DuongDan = f.DuongDan.Trim(),
        Loai = f.Loai.Trim(),
        MaKhau = f.MaKhau,
        MaBuocSx = f.MaBuocSx
    };
}
