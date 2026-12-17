# Dữ liệu kiểm thử chức năng

Bộ `feature-tests-v1` đã được nạp mới vào Docker project `se310-integration` ngày 24/11/2026.
Đây là dữ liệu phát triển local, không phải dữ liệu kinh doanh.
Đã reset toàn bộ database `fashion-store-data` của project này theo yêu cầu. Project
`se310-thesis-be` ở cổng 8080 không bị thay đổi. Frontend `.env.local` dùng API cổng 8082.
Snapshot trước reset được lưu tại `.local-backups/before-reset-*.archive.gz` (không commit).
Catalog (cập nhật 17/12/2026, nhánh `vantri/feat-catalog-data-cleanup`) gồm **57 sản phẩm nam,
622 biến thể, 14 danh mục**: 39 quần áo thuộc 8 loại (áo thun, polo, sơ mi, nỉ & hoodie, áo khoác,
quần dài, quần jean, quần short) lấy từ Coolmate, và 18 phụ kiện thuộc 6 loại (nón, balo, túi, ví,
thắt lưng, tất) gộp lại từ ảnh YaMe trước đây. Mỗi mẫu có tối đa 3 màu, ảnh theo từng màu, có giá
gốc (`compare_at_price`). Ảnh nằm ở frontend `public/images/seed-catalog` (quần áo) và
`public/images/seed-accessories` (phụ kiện). Tên và mô tả đã viết lại; tồn kho, bảng size, dữ liệu
mua hàng và thông tin người dùng là dữ liệu mô phỏng. Nguồn và thời điểm tải từng sản phẩm/ảnh:
`mongo-init/mock-data/catalog-sources.json`.

Từ điển dùng chung (id cố định, API chặn tạo trùng tên/hex):
- Size quần áo `S M L XL 2XL 3XL` (cả quần dài/jean/short); phụ kiện `Free size`;
  thắt lưng `110 cm`/`120 cm`; tất `39-42`/`43-46`. Giá mọi size của một mẫu bằng nhau.
- 25 màu tên dạng câu (`Đen`, `Xanh navy`, `Xám nhạt`, …), 7 chất liệu (Cotton, Denim, Vải tổng hợp,
  Linen, Kaki, Nỉ & len, Da bò), 6 công dụng.
- Tồn kho mặc định 12 (ngưỡng 5). Hết hàng / còn 2 theo `stockOverrides` trong `catalog.json`:
  mỗi danh mục, mẫu thứ 2 hết màu đầu size M (phụ kiện: size đầu), mẫu thứ 3 còn 2 ở mọi size
  của màu đầu; `AT05` hết toàn bộ.

Sản phẩm tình huống lấy ảnh, chất liệu, bảng size và biến thể từ catalog hiện có; ID mới,
SKU `TEST-*`, slug `test-trai-nghiem-*`. Các bản ghi có `seed_suite` và `seed_key`.
Ảnh của bản sao chỉ gồm các màu đang bán của bản sao.

Kiểm tra catalog trong DB (chỉ đọc): `mongo-init/verify-catalog.js` (reset đã tự chạy). Kiểm ảnh frontend
và API: `node scripts/verify-catalog.mjs --api http://localhost:8082/api`.

## Tài khoản

Mật khẩu chung: **`Demo@12345`**.

| Số điện thoại | Mục đích |
| --- | --- |
| `0900000001` | Admin demo hiện có |
| `0900000021` | Nguyễn Minh An: tài khoản chính, đủ dữ liệu giỏ/đơn/đánh giá/voucher/đổi trả |
| `0900000022`–`0900000026` | Khách đã mua và đánh giá sản phẩm đầu tiên từ 1 đến 5 sao |
| `0900000027` | Khách mới: trạng thái rỗng, không có đơn/đánh giá/địa chỉ/giỏ |
| `0900000028` | Bị khóa: kiểm tra không đăng nhập được |

Đăng xuất tài khoản cũ và đăng nhập `0900000021` để thấy dữ liệu mới trong khu vực tài khoản.

## Các tình huống

| Khu vực | Dữ liệu / cách kiểm tra |
| --- | --- |
| Catalog | Tổng 63 sản phẩm, 646 biến thể: 57 sản phẩm nguồn và 6 sản phẩm tình huống (24 biến thể); 5 tình huống đang bán và 1 ẩn. Tìm “Bộ sưu tập trải nghiệm”. Có còn hàng, tồn thấp và hết hàng. Test phân trang, tìm có/không dấu, tên dài, giá, size, màu, chất liệu và danh mục. Ảnh lưu local. |
| Giỏ | 5 dòng: 2 dòng được chọn; một dòng giá lúc thêm cao hơn hiện tại; một biến thể còn 2; một hết hàng; một sản phẩm đã ẩn. Thử tick, tăng/giảm, xóa và cảnh báo không thể mua. |
| Checkout | Dùng 2 dòng được chọn, 2 địa chỉ (nhà/công ty), COD/chuyển khoản và mã giảm giá. Chỉ nhập các thông tin thanh toán đã được cấu hình thật trong Store settings. |
| Đơn hàng | `TEST-PENDING`, `TEST-CONFIRMED`, `TEST-PACKING`, `TEST-SHIPPING`, `TEST-DELIVERED`, `TEST-CANCELLED`, `TEST-DELIVERY_FAILED`, `TEST-RETURNING_TO_SELLER`, `TEST-RETURNED_TO_SELLER`. Mỗi đơn này có 3 dòng, ảnh, size/màu, số lượng, giá và timeline. Có COD và chuyển khoản. |
| Hủy đơn | `TEST-PENDING` hoặc `TEST-CONFIRMED`: hủy từ khách và kiểm tra tồn giữ chỗ được giải phóng. Các đơn chưa giao cho vận chuyển có thể xử lý tiếp từ admin theo quyền hiện có. |
| Trả hàng mới | `TEST-RETURN-6`: đã giao trong hạn và chưa có yêu cầu. `TEST-OUTSIDE-RETURN-WINDOW` đã giao 20 ngày trước, không được trả. |
| Đổi trả | `TEST-RTN-1` → `TEST-RTN-6` lần lượt: requested, awaiting_return, received, refund_pending, refunded, rejected. Có sản phẩm, lý do, sự kiện, số tiền và mã chuyển khoản khi đã hoàn. |
| Đánh giá công khai | `/products/test-trai-nghiem-1`: 5 đánh giá công khai 1–5 sao, điểm trung bình 3.0; mỗi bộ lọc sao có 1 kết quả. |
| Đánh giá cá nhân | Tài khoản chính đã có 1 đánh giá công khai và 1 bị ẩn; sản phẩm đầu tiên đã mua nhưng chưa đánh giá. Thử gửi, xóa và xét quyền chưa mua/đã đánh giá. |
| Voucher | `TEST10`: công khai giảm 10%, tối đa 100.000đ, đơn từ 300.000đ. `TEST50K`: ví giảm 50.000đ, đơn từ 300.000đ. `TESTSHIP`: miễn phí vận chuyển. `TESTEXPIRED`: hết hạn. `TESTUSED`: đã dùng, liên kết đơn và lịch sử sử dụng thật. `TESTDRAFT`: chiến dịch nháp, không được áp dụng. |
| Thông báo | 6 thông báo có nội dung thực tế, 3 đã đọc / 3 chưa đọc. Thử đánh dấu từng mục và tất cả. |
| Nhập kho | Nhà cung cấp “Xưởng may An Nhiên — kiểm thử”; `TEST-PN-1` nháp, `TEST-PN-2` hoàn tất, `TEST-PN-3` đã hủy. Phiếu hoàn tất đã cộng tồn và có movement; giữ biến thể khác tồn thấp để kiểm tra cảnh báo. |
| Dashboard / báo cáo | Đơn có doanh thu đã thu, giảm giá, phí giao hàng, giao thất bại và đổi trả. Lọc 30 ngày để xem bộ mới cùng dữ liệu demo cũ. |
| Phân quyền | Khách không được gọi endpoint admin; tài khoản khóa không đăng nhập. Khách mới không nhìn thấy dữ liệu cá nhân của tài khoản chính. |

## Reset về baseline mới để test lại

Lệnh này **xóa toàn bộ dữ liệu integration**, tạo backup trước khi xóa và nạp lại
catalog snapshot cùng demo/test fixtures, với ngày đơn/voucher tính lại theo thời điểm chạy:

```powershell
./scripts/reset-test-data.ps1
```

Không cần tải lại ảnh. Chỉ khi muốn đổi danh sách mẫu: sửa `scripts/catalog-picks.json`, chạy
`node scripts/import-catalog.mjs` (cần mạng; ghi lại `catalog.json` và ảnh frontend), sau đó reset như trên.
Để phục hồi backup: dừng API và dùng `mongorestore --drop --gzip --archive=<file>`
trong container MongoDB với tài khoản root của môi trường; khởi động API sau khi phục hồi.

## Checklist thao tác nhanh

Mỗi luồng có thể thay đổi baseline. Reset lại khi muốn bắt đầu lượt test độc lập.

| Test | Thao tác | Kết quả mong đợi |
| --- | --- | --- |
| Đăng nhập | Admin / khách chính / khách mới / tài khoản khóa | Đúng quyền; khách mới rỗng; tài khoản khóa bị từ chối |
| Tìm kiếm | Nhập `ao thun`, `áo thun`, `that lung`, rồi chuỗi không có sản phẩm | Tìm có/không dấu; chuỗi không khớp hiển thị trạng thái rỗng |
| Bộ lọc | Chọn danh mục, màu Đen/Xanh navy, size 2XL, chất liệu Linen, khoảng giá; xóa bộ lọc | Danh sách đúng điều kiện, ảnh thẻ đổi theo màu đã lọc; bộ lọc chỉ hiện size/màu có trong danh mục; xóa khôi phục danh sách |
| Chi tiết | Mở một sản phẩm nguồn và `/products/test-trai-nghiem-1` | Ảnh, giá, size, màu, bảng size, đánh giá hiển thị; sản phẩm ẩn không bán công khai |
| Giỏ lỗi | Tăng dòng tồn 2 lên 3; chọn hàng hết/hàng ẩn; kiểm tra dòng đổi giá | Cảnh báo và không cho checkout hàng không thể mua |
| Checkout | Chỉ chọn hàng còn; đổi địa chỉ; thử COD và chuyển khoản | Tổng tiền khớp dòng hàng, phí ship và giảm giá; đơn tạo đúng tài khoản |
| Voucher | Lần lượt thử TEST10, TEST50K, TESTSHIP, TESTEXPIRED, TESTUSED, TESTDRAFT | Áp dụng đúng điều kiện; mã hết hạn/đã dùng/nháp bị từ chối; thử dưới mức tối thiểu |
| Đơn hàng | Mở từng tab trạng thái; mở chi tiết; hủy TEST-PENDING | Đủ dòng/timeline; hủy cập nhật trạng thái và giải phóng tồn giữ chỗ |
| Đổi trả | Dùng TEST-RETURN-6, sau đó thử TEST-OUTSIDE-RETURN-WINDOW | Đơn trong hạn tạo được yêu cầu; đơn ngoài hạn không đủ điều kiện; admin xử lý đúng bước |
| Đánh giá | Lọc 1–5 sao ở sản phẩm test 1; gửi đánh giá hàng đã giao chưa đánh giá | Mỗi sao có 1 đánh giá ban đầu, trung bình 3.0; chặn chưa mua và đánh giá trùng |
| Nhập kho | Hoàn tất TEST-PN-1 rồi thử hoàn tất lần nữa; xem TEST-PN-3 | Tồn cộng đúng một lần, có lịch sử; phiếu hủy không được nhập |
| Thông báo | Đọc một mục rồi đánh dấu tất cả đã đọc | Số chưa đọc giảm tương ứng, trạng thái giữ sau tải lại |
| Phân quyền | Khách truy cập admin; khách mới xem đơn khách chính | API từ chối; không lộ dữ liệu người khác |

Các bước ghi ở trên là checklist thủ công, chưa được chạy tự động trong lần nạp dữ liệu.

## Lệnh xác minh

Tại repo backend:

```powershell
./scripts/seed-feature-tests.ps1
./scripts/seed-feature-tests.ps1 -Verify
node scripts/verify-feature-data.mjs
```

Đổi Docker project bằng `-Project <name>`; API kiểm tra mặc định `http://127.0.0.1:8082/api`,
có thể thay bằng biến môi trường `API_BASE_URL`.

Seed chỉ cài một lần. Khi đã hoàn tất, chạy lại **không ghi dữ liệu**, kể cả khi bạn đã
sửa/xóa đơn, giỏ, đánh giá hay đổi mật khẩu trong lúc test. Không dùng seed `04` để
“refresh”: seed cũ đặt lại tồn kho toàn catalog. Không cần xóa volume hoặc reset database.

Kiểm tra baseline trước khi thao tác: 272 điều kiện liên kết, tiền, timeline, tồn giữ chỗ,
quyền đánh giá và hạn đổi trả; hash toàn bộ collection trước/sau seed bằng nhau.
Kiểm tra API: 32 request thực, không tạo giao dịch. Sau khi tự thao tác, baseline có thể
thay đổi hợp lệ (số sao, giỏ, số đơn…), vì vậy các assertion baseline không còn áp dụng nguyên vẹn.

Ngày của bộ dữ liệu được tính theo lần cài đầu tiên. Voucher và hạn đổi trả sẽ hết hạn
theo thời gian thật; chạy lại không gia hạn ngầm. Ảnh/video đánh giá và phản hồi shop
chưa có API nên bộ này không tạo dữ liệu ngoài contract đó. Không khẳng định mọi luồng
ghi đã được kiểm thử tự động; các tình huống trên dùng để tiếp tục kiểm thử thủ công.
