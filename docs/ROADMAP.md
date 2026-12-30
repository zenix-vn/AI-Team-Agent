# Lộ trình AI-Team

## Tầm nhìn

AI-Team hướng tới một trung tâm điều hành mọi dự án phần mềm bằng đội AI: từ đọc và sửa mã, thiết kế, tạo ảnh đến quản lý Git và phối hợp các công cụ phát triển. Người dùng luôn xem xét và duyệt trước khi thay đổi được đưa vào dự án.

## Trước phiên bản 0.2

**Điểm mạnh:** điều phối Claude, Codex và Gemini; review chéo giữa các hãng; chạy trong Git worktree cách ly; theo dõi chi phí ước tính theo lượt và từng bước.

**Điểm yếu:** giao diện tập trung trong một cửa sổ; mỗi lần chỉ chạy một lượt; chưa có trang quản lý Git/GitHub; chưa có xưởng thiết kế và tạo ảnh.

## 0.2 — Nền tảng

**Mục tiêu:** chuyển từ một màn hình chạy AI thành ứng dụng có quản lý dự án, lịch sử và công cụ Git/thiết kế cơ bản.

**Tính năng và trạng thái theo báo cáo hiện tại:**

- [x] Danh sách dự án: đăng ký, nhập, tạo mới và clone dự án.
- [x] Giao diện điều hướng mới, ban đầu tám trang: Tổng quan, Dự án, Làm việc, Git, Thiết kế, Lịch sử, Nhân sự, Cài đặt; có giao diện sáng/tối lưu theo cài đặt.
- [x] Git cục bộ: trạng thái, diff, lịch sử commit, nhánh, commit, fetch, pull và push có xác nhận đích.
- [x] GitHub qua GitHub CLI: trạng thái đăng nhập, danh sách PR/issue, tạo PR và tạo kho.
- [x] Lịch sử lượt chạy, chi phí ước tính và khôi phục bản chờ theo dự án.
- [x] Xưởng thiết kế cho PNG/JPG, logo SVG và mockup HTML/CSS; xem trước, chọn **Xem và gộp…** để duyệt toàn bộ bản chờ tại **Làm việc → Thay đổi** trước khi gộp, hoặc bỏ thay đổi.
- [x] Nhập dự án mới từ HubFile mỗi lần mở, chỉ nhập Recent lần đầu. Đường dẫn đã gỡ được bỏ qua đến khi người dùng tự thêm lại.
- [x] Bản sao làm việc bắt đầu từ trạng thái hiện tại của dự án, gồm cả phần chưa commit; gộp ba chiều và nhờ nhóm hợp nhất khi xung đột.
- [x] Gộp chọn lọc từng file, tiến độ và chi phí từng bước, hệ màu và style dùng chung.
- [x] Tạo ảnh thật bằng Codex và xem trước ảnh trong tab Thay đổi.
- [x] Quy trình công ty đầy đủ: phân tích yêu cầu, thiết kế dự án, khách duyệt (góp ý thì phân tích lại), thiết kế giao diện, giám đốc duyệt thiết kế, lập trình, kiểm thử và review code, giám đốc nghiệm thu, khách nghiệm thu, bàn giao. Việc nhỏ đi đường ngắn.
- [x] Nhiều nhân viên làm song song (1–8), mỗi người một bàn (git worktree) rồi ghép ba chiều; dự án không có Git thì làm lần lượt.
- [x] Chức vụ mới (phân tích, họa sĩ, kiểm thử viên), phòng ban, tuỳ chọn **Trình tôi duyệt**, lưu hồ sơ công ty theo dự án.
- [x] Trang công ty dạng văn phòng hoạt hình giả lập: sáu phòng, nhân vật tại bàn kèm bong bóng thoại, giấy tờ chuyển giữa các phòng, ngăn hồ sơ dự án, nhân viên và lịch nghỉ.
- [x] Bước cắt giao diện: designer bàn giao ảnh thiết kế, nhân viên cắt giao diện tách asset và dựng mockup tĩnh, kỹ sư dùng lại mockup đó.
- [x] Nghỉ ốm khi AI hết hạn mức: thông báo và lịch nghỉ, người khác nhận bàn giao tại cùng bàn, quyền giám đốc, công ty tạm đóng cửa rồi tự làm tiếp.
- [x] Quy trình 12 bước với ba lần trình khách: hồ sơ thiết kế dự án, giao diện, sản phẩm. Góp ý được tiếp nhận, phân tích và bổ sung vào tài liệu có đánh số bản rồi trình lại.
- [x] Khách duyệt hồ sơ xong thì các phòng Thiết kế, Kỹ thuật, Kiểm định phân tích phần của mình trước khi chia việc; phạm vi đổi ở bước duyệt giao diện thì chia lại phần việc còn lại.
- [x] Làm lại các trang Tổng quan, Dự án, Git, Thiết kế, Lịch sử, Nhân sự, Cài đặt trên một bộ giao diện chung; sửa nhân viên ngay trong app.
- [x] Telegram: thông báo, giao việc, duyệt và góp ý từ điện thoại qua bot của người dùng; chỉ nghe một tài khoản đã ghép.
- [ ] Chạy trọn quy trình 12 bước với AI thật.
- [ ] Kiểm tra tương phản, DPI, bàn phím.
- [ ] Xác minh GitHub trực tuyến.

**Tiêu chí hoàn thành:** các trang nền tảng dùng được trong ứng dụng; thao tác ghi vào dự án có bước duyệt; các kiểm thử lõi tự động đạt; hướng dẫn sử dụng khớp với chức năng đã có.

**Rủi ro:** hành vi GitHub phụ thuộc `gh`, đăng nhập, quyền repo và mạng; tạo ảnh phụ thuộc khả năng của CLI/model; UI mới chưa được kiểm tra đầy đủ về khả năng truy cập và hiển thị.

## 0.3 — Công ty tự hoàn thiện và năng suất

**Đã có trong 0.3.0:**

- [x] Sổ tay công ty: bản sắc, kinh nghiệm theo bước và vị trí, kết quả dự án, thành tích từng model.
- [x] Họp rút kinh nghiệm sau dự án; công ty tự sửa quy tắc và nhân sự trong giới hạn, có bằng chứng và hoàn tác được.
- [x] Kế thừa: thay AI hoặc model ở mọi vị trí một lần, người mới nhận bàn giao từ sổ tay.
- [x] App tự cập nhật từ GitHub Releases, có kiểm tra SHA-256.
- [ ] Đo xem kinh nghiệm có làm các dự án sau tốt hơn, rẻ hơn không.

**Mục tiêu:** giúp người dùng điều hành nhiều đầu việc mà vẫn kiểm soát được tài nguyên và thay đổi.

**Tính năng dự kiến:** chạy nhiều dự án song song có giới hạn cấu hình (hiện mới song song trong một lượt chạy); hàng đợi việc; bảng công việc nhiều dự án; terminal theo dự án; nút build/test riêng cho từng dự án; thư viện mẫu yêu cầu.

**Tiêu chí hoàn thành:** giới hạn song song được thực thi và hiển thị; việc trong hàng đợi có trạng thái rõ ràng; lệnh terminal/build/test chạy đúng thư mục dự án và hiển thị kết quả; mẫu yêu cầu có thể tái sử dụng.

**Rủi ro:** chạy đồng thời làm tăng chi phí và cạnh tranh tài nguyên; lệnh build/test có thể thực thi mã dự án nên cần hiển thị rõ lệnh và thư mục.

## 0.4 — Kết nối

**Mục tiêu:** đưa thông tin dự án và công việc qua lại với các dịch vụ phát triển phổ biến.

**Tính năng dự kiến:** GitLab, Jira/Linear, Figma, VS Code, thông báo và theo dõi CI. Mỗi kết nối có quyền riêng, tắt mặc định và chỉ bật khi người dùng cấu hình.

**Tiêu chí hoàn thành:** từng tích hợp có thể bật/tắt độc lập; quyền được mô tả và giới hạn theo chức năng; lỗi xác thực, mất mạng và trạng thái đồng bộ được hiển thị; không gửi thay đổi ra dịch vụ khi chưa có hành động phù hợp của người dùng.

**Rủi ro:** API và quyền của dịch vụ thay đổi; dữ liệu có thể nhạy cảm; đồng bộ sai có thể tạo hoặc cập nhật công việc ngoài ý muốn.

## 1.0 — Phát hành

**Mục tiêu:** đóng gói AI-Team thành sản phẩm desktop có thể cài đặt và cập nhật đáng tin cậy.

**Tính năng dự kiến:** bộ cài; ký số; giao diện tiếng Anh; kiểm thử giao diện tự động; chuyển sang phiên bản .NET LTS còn được hỗ trợ tại thời điểm phát hành.

**Tiêu chí hoàn thành:** cài, nâng cấp và gỡ cài đặt được kiểm chứng; bản phát hành được ký; cập nhật có kiểm tra tính toàn vẹn và có thể khôi phục khi lỗi; luồng chính được kiểm thử giao diện; cả tiếng Việt và tiếng Anh được rà soát.

**Rủi ro:** chứng thư ký số và hạ tầng cập nhật cần vận hành liên tục; thay đổi .NET có thể ảnh hưởng thư viện/UI; bản địa hóa và kiểm thử giao diện cần bao phủ nhiều cấu hình Windows.

## Nguyên tắc an toàn

- Không push khi chưa có xác nhận rõ ràng của người dùng; hiển thị và xác nhận đúng remote/đích trước khi push.
- Không force push.
- Không lưu token dịch vụ trong AI-Team; dùng cơ chế đăng nhập của công cụ chính thức khi cần. Ngoại lệ duy nhất là token bot Telegram do người dùng tự nhập, được mã hoá bằng tài khoản Windows.
- Từ xa (Telegram) chỉ giao việc, duyệt và dừng. Gộp, commit và push luôn làm trên máy tính.
- Không xoá thư mục dự án. Dọn worktree do ứng dụng tạo chỉ trong quy trình gộp/bỏ thay đổi được người dùng chọn.
- Người dùng xem và duyệt thay đổi trước khi áp dụng vào dự án.
