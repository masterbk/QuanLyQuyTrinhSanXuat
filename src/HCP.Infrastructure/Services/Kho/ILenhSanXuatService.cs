using HCP.Domain.Entities.Business;
using HCP.Domain.Enums;

namespace HCP.Infrastructure.Services.Kho;

/// <summary>
/// Một ảnh lô thành phẩm đã được tầng web lưu xuống đĩa: tên gốc để hiển thị và đường dẫn phục vụ lại.
/// </summary>
public sealed record AnhLoSanXuat(string TenFile, string DuongDan);

/// <summary>Ảnh gửi kèm khi hoàn thành lệnh, gắn với MỘT dòng sản phẩm (mỗi dòng là một lô riêng).</summary>
public sealed record AnhTheoSanPham(int SanPhamId, IReadOnlyList<AnhLoSanXuat> Anh);

/// <summary>Nhu cầu nguyên liệu cho một lệnh sản xuất (để xem trước và kiểm tra đủ tồn).</summary>
public sealed record NguyenLieuCanDto(
    string MaNguyenLieu,
    string TenNguyenLieu,
    string? DonViTinh,
    decimal Can,
    /// <summary>Tồn CÒN HẠN - đúng phần được phép trừ khi hoàn thành lệnh.</summary>
    decimal Ton,
    bool Du,
    /// <summary>Tồn đã hết hạn, không được dùng cho sản xuất; chỉ để giải thích cho người dùng.</summary>
    decimal TonHetHan = 0);

/// <summary>
/// Lệnh sản xuất nội bộ: mỗi lệnh gồm NHIỀU thành phẩm, mỗi thành phẩm là một lô riêng có
/// quy trình và các khâu (người thực hiện + cơ sở). Khi hoàn thành thì trừ tồn nguyên liệu
/// (FEFO - lô hết hạn trước xuất trước) và nhập thành phẩm vào kho.
/// </summary>
public interface ILenhSanXuatService
{
    Task<IReadOnlyList<LenhSanXuat>> LayTatCaAsync(CancellationToken ct = default);

    /// <summary>
    /// Danh sách lệnh đã LỌC TRÊN DB theo khoảng ngày sản xuất + trạng thái (sắp mới nhất trước) - cho màn web,
    /// tránh tải toàn bộ lịch sử.
    /// </summary>
    Task<IReadOnlyList<LenhSanXuat>> LayTheoLocAsync(DateOnly? tuNgay, DateOnly? denNgay, TrangThaiLenhSX? trangThai,
                                                    CancellationToken ct = default);

    /// <summary>
    /// Một TRANG lệnh (lọc + phân trang trên DB), kèm tổng số. <paramref name="maCuaToi"/> != null: chỉ lấy
    /// lệnh có khâu mà người đó thực hiện. Dùng cho API app.
    /// </summary>
    Task<(IReadOnlyList<LenhSanXuat> Items, int Tong)> LayTrangAsync(int trang, int soDong,
        TrangThaiLenhSX? trangThai, string? maCuaToi, DateOnly? tuNgay = null, DateOnly? denNgay = null,
        CancellationToken ct = default);

    Task<LenhSanXuat?> LayTheoIdAsync(int id, CancellationToken ct = default);

    /// <summary>Đọc bản mới nhất để đổ vào form sửa - KHÔNG theo dõi thay đổi, xem
    /// <see cref="HCP.Infrastructure.Services.DanhMuc.IDanhMucService{T}.LayDeSuaAsync"/>.</summary>
    Task<LenhSanXuat?> LayDeSuaAsync(int id, CancellationToken ct = default);

    /// <summary>Tra lệnh theo mã lệnh - app quét mã QR của lệnh (nội dung "LSX:&lt;mã lệnh&gt;").</summary>
    Task<LenhSanXuat?> LayTheoMaAsync(string maLenh, CancellationToken ct = default);

    /// <summary>
    /// Nhân viên sản xuất tham gia lệnh "Mới tạo": gắn vào ĐÚNG các khâu đã chọn và gỡ khỏi các khâu còn lại
    /// (quét lại để chỉnh), chọn rỗng = rời lệnh. Ghi nhận thời điểm tham gia.
    /// </summary>
    Task<KetQuaThaoTac> ThamGiaAsync(int lenhId, string maNhanSu, IReadOnlyCollection<int> khauIds,
                                     CancellationToken ct = default);

    /// <summary>
    /// Nguyên liệu cần cho TOÀN BỘ các dòng sản phẩm tại một kho, kèm tồn hiện có.
    /// Nhu cầu của các dòng dùng chung một nguyên liệu được CỘNG DỒN rồi mới so với tồn.
    /// </summary>
    Task<IReadOnlyList<NguyenLieuCanDto>> TinhNguyenLieuCanAsync(
        IReadOnlyList<(string MaThanhPham, decimal SoLuong)> dong, string maKho, CancellationToken ct = default);

    Task<KetQuaThaoTac> TaoAsync(LenhSanXuat lenh, CancellationToken ct = default);

    /// <summary>
    /// Sửa lệnh (theo lenh.Id) - chỉ khi còn "Mới tạo", tức chưa động vào kho. Ghi đè toàn bộ
    /// danh sách sản phẩm và khâu theo dữ liệu gửi lên.
    /// </summary>
    Task<KetQuaThaoTac> CapNhatAsync(LenhSanXuat lenh, CancellationToken ct = default);

    /// <summary>
    /// Hoàn thành lệnh: trừ nguyên liệu (FEFO) + nhập thành phẩm cho mọi dòng. Chỉ chạy khi còn
    /// "Mới tạo". MỖI dòng sản phẩm bắt buộc kèm ít nhất 1 ảnh lô. Nếu có sửa lại người thực hiện
    /// hoặc cơ sở của khâu thì truyền qua <paramref name="khauSuaLai"/>.
    /// <paramref name="coQuyenNhapLieu"/> = true (quản trị cơ sở/nhân viên nhập liệu) thì luôn hoàn thành
    /// được; false thì bắt buộc <paramref name="maNguoiThucHien"/> phải có mặt trong danh sách người thực
    /// hiện của ÍT NHẤT một khâu của lệnh - dùng cho nhân viên sản xuất chỉ được hoàn thành lệnh mình
    /// tham gia.
    /// </summary>
    Task<KetQuaThaoTac> ThucHienAsync(
        int id,
        IReadOnlyList<AnhTheoSanPham> anhTheoSanPham,
        IReadOnlyList<LenhSanXuatKhau>? khauSuaLai = null,
        bool coQuyenNhapLieu = true,
        string? maNguoiThucHien = null,
        IReadOnlyDictionary<int, DateOnly?>? hanSuDungTheoSanPham = null,
        CancellationToken ct = default);

    /// <summary>Xoá lệnh (chỉ xoá được lệnh chưa thực hiện).</summary>
    Task<KetQuaThaoTac> XoaAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Huỷ lệnh ĐÃ HOÀN THÀNH: ghi bút toán đảo trong sổ kho (trả nguyên liệu về đúng lô đã trừ,
    /// thu hồi thành phẩm của mọi dòng) rồi chuyển lệnh sang "Đã huỷ". Dữ liệu gốc được giữ nguyên
    /// để truy xuất. Chặn nếu thành phẩm của bất kỳ lô nào đã bị bán/dùng tiếp.
    /// </summary>
    Task<KetQuaThaoTac> HuyAsync(int id, string? lyDo, CancellationToken ct = default);
}
