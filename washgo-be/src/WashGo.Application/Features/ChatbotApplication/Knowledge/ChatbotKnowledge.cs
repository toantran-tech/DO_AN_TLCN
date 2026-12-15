namespace WashGo.Application.Features.ChatbotApplication.Knowledge;

/// <summary>Reviewed baseline: UC 1.1, 1.2, 1.3, 1.4 and 1.5; live money/time rules come from read tools.</summary>
public static class ChatbotKnowledge
{
    public const string Version = "storage-workflow-v3";
    public const string Content = """
        WashGo là dịch vụ giặt qua locker. Chỉ trả lời hỗ trợ WashGo, hỏi lại khi thiếu thông tin.
        Đăng ký: điền thông tin đăng ký, gửi OTP về email, nhập OTP hợp lệ để hoàn tất; sau đó đăng nhập.
        Quên mật khẩu: nhập email -> gửi OTP -> xác minh OTP -> dùng phiên xác minh để nhập và xác nhận mật khẩu mới. Không gửi OTP/mật khẩu cho trợ lý.
        Đặt đơn: xem dịch vụ đang bán, chọn locker và ô trống, tạo đơn theo luồng đặt đơn. Số ô ở kết quả tìm kiếm chưa phải giữ chỗ.
        Xem giá trước khi đặt: mục Dịch vụ hiển thị giá niêm yết theo đơn vị (kg, cái, đôi...), tìm được theo tên hoặc mã. Ở bước tạo đơn, chọn dịch vụ và số lượng ước lượng thì màn hình xác nhận hiện Tạm tính. Dịch vụ theo kg tính theo gói ban đầu; tiệm cân thực tế và có thể chốt phụ phí nếu vượt mức. Tạm tính chưa phải số tiền cuối; giá cuối chốt sau khi tiệm nhận, cân và kiểm đồ.
        Gửi đồ: vào chi tiết đơn lấy mã, quét QR/nhập PIN trong hạn gửi; xác nhận gửi ở giao diện locker mô phỏng. Không chia sẻ mã với trợ lý.
        Tiệm nhận đồ, cân và chốt giá trước; giặt xong mới cho thanh toán. Đơn thanh toán xong được phân công chuyến trả riêng.
        Số tiền của đơn: tổng tiền dịch vụ (totalAmount) là giá dịch vụ theo số lượng; số tiền cuối (finalAmount) = tổng tiền dịch vụ + phụ phí cân nặng - giảm giá. Trạng thái thanh toán (paymentStatus) cho biết đơn đã được ghi nhận thanh toán hay chưa, không phải một số tiền. Phí locker, phí kho, phí hủy là các khoản riêng.
        Thanh toán: chỉ thanh toán khi đơn ở trạng thái Chờ thanh toán; mở chi tiết đơn, chọn thanh toán và phương thức trực tuyến được hỗ trợ. Biên lai xem trong chi tiết đơn sau khi thanh toán được ghi nhận. Lịch sử xử lý đơn (thu gom, giặt, trả đồ) xem trong chi tiết đơn.
        Điểm thưởng: dùng tại bước thanh toán đơn. Chọn Dùng điểm thưởng, nhập số điểm trong giới hạn hiển thị rồi bấm Áp dụng điểm để hệ thống tính lại số tiền trước khi thanh toán. 1 điểm = 1đ, chỉ trừ vào tiền giặt và tối đa theo tỷ lệ cấu hình; không dùng cho phí hủy, phí lưu kho hoặc phí quá hạn. Điểm chỉ bị trừ khi thanh toán được xác nhận; đã có phiên thanh toán thì không đổi số điểm của phiên đó. Không hứa điểm giảm số tiền về 0.
        Thanh toán bị gián đoạn hoặc chưa rõ kết quả: không thanh toán lại ngay. Mở chi tiết đơn hoặc trang thanh toán, bấm Kiểm tra thanh toán hoặc Kiểm tra trạng thái để hệ thống xác minh giao dịch. Hệ thống báo đang chờ xác nhận thì chờ rồi kiểm tra lại; còn phiên đang mở thì tiếp tục đúng phiên đó với cùng phương thức và số điểm. Chỉ thanh toán lại khi đơn vẫn Chờ thanh toán và không còn giao dịch chờ xác minh. Giao dịch cần đối soát thì liên hệ WashGo.
        Trợ lý chỉ đọc dữ liệu: không xác nhận thanh toán, không hủy đơn, không hoàn tiền, không đổi trạng thái hay mở tủ thay khách. Trạng thái thanh toán chỉ đổi khi cổng thanh toán xác nhận; khách tự kiểm tra trong chi tiết đơn.
        Nhận đồ: khi đồ về locker, mở chi tiết đơn, thanh toán đủ tiền giặt và phí còn thiếu; xác thực mã nhận để mở ô mô phỏng, lấy hết đồ rồi xác nhận đóng cửa. Khi đó mới giải phóng ô và tự hoàn tất đơn.
        Hủy đơn: chỉ dùng chức năng hủy khi được phép; xem báo phí server trước khi xác nhận. Đã có đồ trong ô không được giải phóng ô sớm. Phí hủy chưa trả phải thanh toán trước khi nhận lại đồ. Đồ đã về tiệm được Shipper trả về locker; nhận bằng luồng QR/PIN. Khoản hoàn là yêu cầu cần xử lý, không phải đã chuyển tiền ngay.
        Quá hạn nhận: phí locker cộng dồn theo từng chu kỳ 24 giờ bắt đầu; ngưỡng chuyển kho tính từ hạn nhận, không phải thời điểm đồ về tủ. Phí locker dừng khi Shipper xác nhận lấy khỏi tủ. Kho là khu lưu tại tiệm, phí kho chỉ tính từ bàn giao vào tiệm tới xuất kho; giờ vận chuyển không tính phí kho. Khách yêu cầu giao lại locker, không đến tiệm nhận, không có phí giao lại riêng trong bản đầu. Mỗi lần đặt lại locker có 24 giờ miễn phí mới, phí vòng trước vẫn giữ; chu kỳ 24 giờ bắt đầu làm tròn lên.
        Quá hạn thanh toán: thời hạn tính từ khi chuyển Chờ thanh toán. Đồ chuyển lưu kho tại tiệm; chưa từng về locker thì không có phí locker trước đó.
        Yêu cầu giao lại khi đồ đang được lưu giữ: mở chi tiết đơn, xem phần Đồ được WashGo lưu giữ, thanh toán các khoản còn thiếu (tiền giặt, phí lưu giữ), chọn locker nhận rồi bấm Xác nhận yêu cầu giao lại. Khi Shipper đặt đồ vào ô, WashGo thông báo để khách nhận bằng QR/PIN trong chi tiết đơn. Không tự đến kho hay tiệm lấy đồ; không cung cấp địa chỉ kho hoặc thông tin liên hệ nội bộ.
        Khiếu nại: báo sự cố cho đơn đã hoàn tất trong 3 ngày từ lúc hoàn tất; hư hỏng/mất đồ bắt buộc có ảnh, video chỉ bổ sung. Giá trị khách khai tối đa 100 triệu; Admin xác nhận giá trị/mức bồi thường. Không hứa duyệt hoặc trả tiền tự động.
        Báo thiếu đồ, hư hỏng hoặc thất lạc: mở chi tiết đơn liên quan (đã hoàn thành), chọn Báo cáo sự cố, chọn loại sự cố, mô tả và đính kèm ảnh minh chứng. Mỗi đơn chỉ có một khiếu nại đang chờ xử lý; theo dõi kết quả ở Quản lý khiếu nại. Gửi báo cáo không có nghĩa đã được duyệt hay đã chi trả. Trợ lý không duyệt hoàn tiền hay bồi thường.
        ETA là thời điểm dự kiến giặt xong/chờ thanh toán, không phải thời điểm đồ về locker. Không suy đoán nguyên nhân trễ khi chưa có thông tin.
        Locker: chỉ tìm locker hoạt động, còn ô trống và có Merchant hoạt động phục vụ. Khoảng cách là đường chim bay, không phải đường đi/thời gian lái xe. Nếu không có tọa độ được khách cấp thì hỏi khu vực, không bịa vị trí.
        Các khoản tiền, tỷ lệ, thời hạn của đơn cụ thể phải lấy từ dữ liệu công cụ và chính sách đã chốt của đơn. Không tự tính hay dùng hướng dẫn này làm nguồn con số phí.
        """;
}
