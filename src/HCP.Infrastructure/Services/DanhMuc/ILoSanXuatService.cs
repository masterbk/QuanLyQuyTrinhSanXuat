using HCP.Domain.Entities.Business;

namespace HCP.Infrastructure.Services.DanhMuc;

/// <summary>Service Lô sản xuất = danh mục Batch + phân trang server cho màn Lô (dữ liệu lớn dần).</summary>
public interface ILoSanXuatService : IDanhMucService<Batch>
{
    /// <summary>Một trang lô (sắp theo ngày nhập giảm dần, mã lô) + tổng số - phân trang trên DB.</summary>
    Task<(IReadOnlyList<Batch> Trang, int TongSo)> LayTrangAsync(int trang, int soDong, CancellationToken ct = default);
}
