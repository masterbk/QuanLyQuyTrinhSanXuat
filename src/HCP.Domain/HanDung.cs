namespace HCP.Domain;

/// <summary>
/// Quy ước về hạn sử dụng của lô, dùng chung cho bán hàng (xuất bán) và sản xuất (tiêu hao nguyên liệu)
/// để hai nơi không lệch nhau.
/// </summary>
public static class HanDung
{
    /// <summary>
    /// Lô đã hết hạn tính tới ngày <paramref name="moc"/> (thường là hôm nay theo giờ Việt Nam -
    /// xem <see cref="GioVietNam.HomNay"/>).
    ///
    /// Lô KHÔNG khai hạn dùng thì không coi là hết hạn: nhiều mặt hàng vốn không có hạn, chặn nhầm
    /// sẽ làm tắc cả việc xuất kho lẫn việc sản xuất.
    /// </summary>
    public static bool DaHetHan(DateOnly? hanSuDung, DateOnly moc) => hanSuDung is { } h && h < moc;
}
