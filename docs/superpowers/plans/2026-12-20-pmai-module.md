# Module PM-AI trên FCT System (:3000) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trang Trợ lý kiểu Open WebUI + bong bóng chat + Cài đặt Zalo trong FCT System :3000, PM-AI :8082 làm API (đăng nhập bằng cookie FCT System).

**Architecture:** React gọi thẳng PM-AI `/api/web/*` (CORS có credentials, cookie `pms2_auth` đi kèm vì cùng host). PM-AI hỏi PMSystem2 `GET /api/auth/me` (cache 30 s) để biết ai và quyền gì. Câu trả lời sinh trong một luồng worker đẩy mảnh chữ vào hàng đợi; response NDJSON chỉ đọc hàng đợi, nên đóng tab / bấm Dừng không làm rò kết nối DB.

**Tech Stack:** PM-AI: Python 3, FastAPI/Starlette, psycopg 3 + psycopg_pool, httpx, pytest (cluster PG tạm cổng 5439). PMSystem2: .NET 10 (AuthChecks console), React 19 + Vite 8 + Tailwind 4 + lucide-react + axios, `node --test`; thêm `react-markdown` + `remark-gfm`.

**Spec:** `docs/superpowers/specs/2026-12-20-pmai-module-design.md` (repo PMSystem2).

**Hai repo, hai nhánh:**
- PM-AI `D:\1. Project\PM-AI`: tạo nhánh `pmai-web-chat` từ `pms2-auth` (Task 1–5). Lệnh test: `.venv/Scripts/python -m pytest -q` (chạy từ thư mục repo).
- PMSystem2 `D:\1. Project\PMSystem2`: nhánh `pmai-module` (Task 6–9). Kiểm `git branch --show-current` trước mỗi commit (có thể có phiên Claude khác trong repo).

## Global Constraints

- Không giữ kết nối DB của PM-AI trong lúc chờ model; mọi thao tác DB là `with pool.connection()` ngắn. Pool web tối đa 2, role `pmai_app` CONNECTION LIMIT 3.
- Không đụng cổng 5000, không thêm tải PMSystem2 ngoài `GET /api/auth/me` có cache 30 s, tối đa 500 mục.
- Bảng mới chỉ ở schema `ai`; không đụng bảng của PMSystem2.
- Cuộc trò chuyện của người khác → **404** ở mọi endpoint.
- `kind == "screen"` → 403 `screen_account`; `mustChangePassword` → 403 `must_change_password`; trang Trợ lý cần xem `pmai/chat`, Zalo cần xem `pmai/zalo`, admin Zalo cần `isAdmin`.
- Lệnh ghi (POST/PATCH/DELETE) cần header `X-PMS2: 1`, thiếu → 403 `csrf`.
- Lỗi JSON dạng `{ "code": ..., "message": <tiếng Việt> }` như PMSystem2.
- Không log cookie, khóa, nội dung câu hỏi (chỉ độ dài, mã cuộc).
- Lịch sử gửi model: PM 5 lượt, Tự do 10 lượt. Tiêu đề tự đặt = 60 ký tự đầu câu hỏi đầu. Tiêu đề đổi tay 1–100 ký tự. Câu hỏi 1–4000 ký tự.
- Ollama: `{chat_url}/api/chat`, `stream: true`, `options.temperature = 0.3`, timeout 120 s.
- Trả lời lỗi model: `"Trợ lý đang bận, thử lại sau."`. Dừng mà chưa có chữ: lưu `"(đã dừng)"`.
- Bot Zalo không tự kiểm lại quyền (anh chốt cách 2); admin gỡ tay.
- Không chạy `npm run build` vào `frontend/dist`; kiểm build bằng `npx vite build --outDir <scratchpad>/pmai-build`.
- Commit theo đường dẫn cụ thể, không `git commit -a`; không commit `.env`, `backend/publish*`, script deploy chưa track, thay đổi `.gitignore`/`Backup_Log2` của anh.
- Không restart dịch vụ thật trong lúc làm; triển khai là bước riêng, hỏi anh trước.

## Review Focus

1. Đóng tab / bấm Dừng giữa lúc đang trả lời → worker dừng đọc Ollama, gọi `finish(mid,"")`, lưu phần đã có, không treo kết nối pool. (Task 3 `test_stop_saves_partial`, Task 4 `test_disconnect_stops_reply`.)
2. Pool chỉ 1 kết nối, một câu trả lời đang chạy → người khác vẫn mở danh sách cuộc được. (Task 4 `test_list_works_while_reply_streams`.)
3. Người B dùng id cuộc của người A ở mọi endpoint → 404, không đổi dữ liệu A. (Task 4 `test_other_users_conversation_is_404`.)
4. PMSystem2 tắt/chậm khi kiểm cookie → 503 `auth_unavailable` sau ≤ 5 s, không 500. (Task 2 `test_pms2_down_raises_unavailable`, Task 4 `test_auth_unavailable_is_503_json`.)
5. Ollama lỗi giữa chừng sau vài mảnh, hoặc gói NDJSON/UTF-8 bị cắt giữa chừng ở trình duyệt → dòng `error`, không lưu tin assistant, Trả lời lại vẫn chạy; parser ghép đúng. (Task 3 `test_midstream_error_saves_nothing`, Task 4 `test_regenerate_after_error`, Task 7 `ndjson_parser_handles_split_chunks`.)

---

### Task 1: Cấu hình + bảng chat + kho cuộc trò chuyện (PM-AI)

**Files:**
- Create: `db/006_web_chat.sql`, `pmai/webchat/__init__.py`, `pmai/webchat/store.py`, `tests/test_webchat_store.py`
- Modify: `pmai/config.py`, `tests/conftest.py`, `.env.example`

**Interfaces:**
- Produces:
  - `Settings.web_origins: tuple[str, ...] = ("http://10.224.189.245:3000", "http://10.7.12.61:3000", "http://localhost:3000")` (env `PMAI_WEB_ORIGINS`, phân tách dấu phẩy, bỏ khoảng trắng/rỗng); `Settings.zalo_link_url: str = "http://10.7.12.61:3000/#pmai/zalo"` (env `PMAI_ZALO_LINK_URL`); `Settings.pms2_url` mặc định đổi thành `"http://127.0.0.1:5100"` (cả `get_settings` và `.env.example`).
  - `pmai/webchat/store.py`: `HISTORY_TURNS = {"pm": 5, "free": 10}`; `NEW_TITLE = "Cuộc mới"`; `@dataclass(frozen=True) class Turn: mode: str; question: str; history: list[tuple[str, str]]`
  - `create_conversation(conn, owner: str, mode: str) -> dict` (keys `id, title, mode, updated_at`; mode ngoài `pm/free` → `ValueError`)
  - `list_conversations(conn, owner: str, q: str | None = None, limit: int = 200) -> list[dict]` (mới nhất trước theo `updated_at DESC, id DESC`; `q` tìm `ILIKE` theo tiêu đề, escape `%` `_` `\`)
  - `rename_conversation(conn, owner, cid: int, title: str) -> bool`; `delete_conversation(conn, owner, cid) -> bool`
  - `list_messages(conn, owner, cid) -> list[dict] | None` (keys `id, role, content, created_at`; None nếu không phải của owner)
  - `add_message(conn, cid: int, role: str, content: str) -> int` (cập nhật `updated_at` của cuộc)
  - `begin_turn(conn, owner, cid, question: str) -> Turn | None` — kiểm sở hữu, lấy lịch sử trước câu này, lưu tin `user`, nếu cuộc chưa có tin và tiêu đề còn `NEW_TITLE` thì đặt tiêu đề = câu hỏi gộp khoảng trắng, cắt 60 ký tự.
  - `begin_regenerate(conn, owner, cid) -> Turn | None` — xóa tin cuối nếu là `assistant`; tin cuối còn lại phải là `user` (không thì None); history là các lượt trước nó.
  - Ghép lịch sử: duyệt tin theo `id`, một lượt = `user` ngay sau là `assistant`; `user` không có trả lời (lỗi) bị bỏ; lấy `HISTORY_TURNS[mode]` lượt cuối.

- [ ] **Step 1: Tạo nhánh** `git switch -c pmai-web-chat pms2-auth` (trong PM-AI). Expected: `Switched to a new branch 'pmai-web-chat'`.
- [ ] **Step 2: Viết `db/006_web_chat.sql`** đúng bảng của spec mục 4.2 (`CREATE TABLE IF NOT EXISTS`, index `web_conversations_owner_idx (owner, updated_at DESC)`, `web_messages_conv_idx (conversation_id, id)`, `content text NOT NULL`, `role ... NOT NULL`). Thêm dòng chú thích: `ai.zalo_links.user_email` từ nay chứa mã nhân viên PMSystem2. Trong `conftest.py`: chạy thêm `006` sau `005`, thêm `"web_messages", "web_conversations"` vào đầu `AI_DATA_TABLES`.
- [ ] **Step 3: Viết test** `tests/test_webchat_store.py` (dùng fixture `app_conn`):

```python
def test_create_and_list_newest_first(app_conn):
    a = create_conversation(app_conn, "u1", "pm"); b = create_conversation(app_conn, "u1", "free")
    create_conversation(app_conn, "u2", "pm")
    assert [c["id"] for c in list_conversations(app_conn, "u1")] == [b["id"], a["id"]]
    assert a["title"] == "Cuộc mới" and a["mode"] == "pm"

def test_bad_mode_rejected(app_conn):
    with pytest.raises(ValueError): create_conversation(app_conn, "u1", "x")

def test_search_escapes_wildcards(app_conn):
    c = create_conversation(app_conn, "u1", "pm"); rename_conversation(app_conn, "u1", c["id"], "NTF 100%")
    create_conversation(app_conn, "u1", "pm")
    assert [x["id"] for x in list_conversations(app_conn, "u1", q="100%")] == [c["id"]]
    assert list_conversations(app_conn, "u1", q="_") == []

def test_first_question_sets_title(app_conn):
    c = create_conversation(app_conn, "u1", "pm")
    t = begin_turn(app_conn, "u1", c["id"], "  NTF   hôm nay " + "x" * 80)
    assert t.question.startswith("  NTF") and t.history == [] and t.mode == "pm"
    title = list_conversations(app_conn, "u1")[0]["title"]
    assert title.startswith("NTF hôm nay x") and len(title) == 60

def test_history_pairs_and_limit(app_conn):
    c = create_conversation(app_conn, "u1", "pm")
    for i in range(7):
        begin_turn(app_conn, "u1", c["id"], f"q{i}"); add_message(app_conn, c["id"], "assistant", f"a{i}")
    begin_turn(app_conn, "u1", c["id"], "lỗi")            # không có trả lời → bị bỏ khỏi lịch sử
    t = begin_turn(app_conn, "u1", c["id"], "q8")
    assert t.history == [(f"q{i}", f"a{i}") for i in range(2, 7)]

def test_other_owner_gets_none(app_conn):
    c = create_conversation(app_conn, "u1", "pm")
    assert begin_turn(app_conn, "u2", c["id"], "x") is None
    assert list_messages(app_conn, "u2", c["id"]) is None
    assert not rename_conversation(app_conn, "u2", c["id"], "y") and not delete_conversation(app_conn, "u2", c["id"])
    assert begin_regenerate(app_conn, "u2", c["id"]) is None

def test_regenerate_drops_last_answer(app_conn):
    c = create_conversation(app_conn, "u1", "free")
    begin_turn(app_conn, "u1", c["id"], "q0"); add_message(app_conn, c["id"], "assistant", "a0")
    begin_turn(app_conn, "u1", c["id"], "q1"); add_message(app_conn, c["id"], "assistant", "a1")
    t = begin_regenerate(app_conn, "u1", c["id"])
    assert t.question == "q1" and t.history == [("q0", "a0")]
    assert [m["content"] for m in list_messages(app_conn, "u1", c["id"])] == ["q0", "a0", "q1"]

def test_delete_cascades(app_conn):
    c = create_conversation(app_conn, "u1", "pm"); begin_turn(app_conn, "u1", c["id"], "q")
    assert delete_conversation(app_conn, "u1", c["id"])
    assert app_conn.execute("SELECT count(*) AS n FROM ai.web_messages").fetchone()["n"] == 0

def test_settings_env(monkeypatch):  # cấu hình mới
    for k, v in {"PMAI_DB_DSN": "x", "PMAI_SECRET": "s", "PMAI_WEB_ORIGINS": " http://a:3000, ,http://b:3000 ",
                 "PMAI_ZALO_LINK_URL": "http://z/#pmai/zalo"}.items():
        monkeypatch.setenv(k, v)
    monkeypatch.delenv("PMAI_PMS2_URL", raising=False)
    monkeypatch.setattr(config, "_load_dotenv", lambda p: None)  # không đọc .env thật
    get_settings.cache_clear()
    try:
        s = get_settings()
        assert s.web_origins == ("http://a:3000", "http://b:3000")
        assert s.zalo_link_url == "http://z/#pmai/zalo" and s.pms2_url == "http://127.0.0.1:5100"
    finally:
        get_settings.cache_clear()
```

- [ ] **Step 4: Chạy** `.venv/Scripts/python -m pytest tests/test_webchat_store.py -q` → Expected: FAIL (`ModuleNotFoundError: pmai.webchat`).
- [ ] **Step 5: Cài đặt** `pmai/webchat/store.py` và `config.py` theo Interfaces. Câu `SELECT ... FOR UPDATE` không cần (autocommit, một người một cuộc).
- [ ] **Step 6: Chạy** lại file test → Expected: PASS. Chạy cả bộ `.venv/Scripts/python -m pytest -q` → Expected: toàn bộ pass (trước đó 401).
- [ ] **Step 7: Commit** `git add -- db/006_web_chat.sql pmai/webchat pmai/config.py tests/conftest.py tests/test_webchat_store.py .env.example` rồi `git commit -m "webchat: bảng và kho cuộc trò chuyện" -- <cùng các đường dẫn>`.

### Task 2: Nhận diện người dùng qua cookie FCT System (PM-AI)

**Files:**
- Create: `pmai/webchat/identity.py`, `tests/test_webchat_identity.py`

**Interfaces:**
- Produces:
  - `class AuthUnavailable(Exception)`
  - `class Pms2Auth: __init__(self, pms2_url: str, client: httpx.Client | None = None, ttl: float = 30.0, clock: Callable[[], float] = time.monotonic, max_entries: int = 500)`; `me(self, cookie_header: str) -> dict | None`
    - Chỉ lấy các cookie có tên bắt đầu `pms2_auth` (ASP.NET có thể chia `pms2_authC1`…), ghép lại `name=value; ...` theo thứ tự gốc. Không có → `None`, không gọi mạng.
    - `GET {pms2_url}/api/auth/me` header `Cookie: <chuỗi đó>`, timeout 5 s. 200 → dict JSON; 401/403 → `None`; mã khác hoặc `httpx.HTTPError` → `AuthUnavailable`.
    - Cache chỉ kết quả 200, khóa = SHA-256 hex của chuỗi cookie, hết hạn sau `ttl`; quá `max_entries` thì xóa mục cũ nhất. Có `threading.Lock`.
  - `can_view(me: dict, page: str) -> bool` — `isAdmin` → True; `permissions[page] in ("view", "edit")`.

- [ ] **Step 1: Viết test** dùng `httpx.MockTransport` và đồng hồ giả:

```python
def test_forwards_only_pms2_cookies_and_caches():  # 2 lần me() trong 30 s → 1 request; header Cookie == "pms2_auth=abc"
def test_chunked_cookie_forwarded():               # "x=1; pms2_authC1=a; pms2_authC2=b" → "pms2_authC1=a; pms2_authC2=b"
def test_cache_expires_after_ttl():                # clock +31 → request thứ 2
def test_no_cookie_no_request():                   # me("session=1") is None, handler không được gọi
def test_401_is_none_and_not_cached():             # 401 hai lần → 2 request, cả hai None
def test_pms2_down_raises_unavailable():           # handler ném httpx.ConnectError → AuthUnavailable; 500 → AuthUnavailable
def test_cache_bounded():                          # max_entries=2, 3 cookie khác nhau → cookie đầu bị gọi lại
def test_can_view():                               # admin True; {"pmai/chat":"view"} True cho chat, False cho zalo
```

- [ ] **Step 2: Chạy** `.venv/Scripts/python -m pytest tests/test_webchat_identity.py -q` → Expected: FAIL (module chưa có).
- [ ] **Step 3: Cài đặt** `identity.py` theo Interfaces (dùng `http.cookies` không được vì giá trị cookie ASP.NET có ký tự lạ: tự tách theo `;` rồi `=` đầu tiên).
- [ ] **Step 4: Chạy** lại → Expected: PASS; cả bộ pass.
- [ ] **Step 5: Commit** `pmai/webchat/identity.py tests/test_webchat_identity.py` — `"webchat: nhận diện qua /api/auth/me của PMSystem2"`.

### Task 3: Bộ sinh câu trả lời có stream (PM-AI)

**Files:**
- Create: `pmai/webchat/reply.py`, `tests/test_webchat_reply.py`
- Modify: `pmai/zalo/chat.py` (dùng chung `build_messages`)

**Interfaces:**
- Consumes: `Turn` (Task 1); `Assistant.prepare(message, message_id, history, base_url) -> dict` (`kind` ∈ query/clarify/kb/error/none, `context`), `Assistant.finish(message_id, content) -> str` (clarify trả câu hỏi lại bất kể `content`); `now_text()` và `strip_data()` có sẵn.
- Produces:
  - `pmai/zalo/chat.py`: `build_messages(system_prompt: str, now: str, context: str | None, history: list[tuple[str, str]], question: str) -> list[dict]` — đúng như `Chatter.answer` đang ghép (system = prompt + `\n\n` + now [+ `\n\n` + context]; trả lời cũ qua `strip_data`). `Chatter.answer` gọi hàm này (chỉ truyền context khi `kind != "none"`); test Zalo cũ phải pass nguyên.
  - `reply.py`: `FREE_PROMPT` = `"Bạn là trợ lý AI nói tiếng Việt cho nhân viên bảo trì (PM) của nhà máy SMT/PCBA. Trả lời ngắn gọn, rõ ràng. Không bịa số liệu sản xuất của nhà máy; nếu được hỏi số liệu NTF, Re-test, RTY, jig, trạm thì nhắc người dùng chuyển sang chế độ \"PM - Trợ lý\"."`; `BUSY_TEXT = "Trợ lý đang bận, thử lại sau."`; `STOPPED_TEXT = "(đã dừng)"`.
  - `class ReplyEngine: __init__(self, get_assistant: Callable[[], Any], chat_url: str, model: str, pm_prompt: str, save: Callable[[int, str], None], client: httpx.Client | None = None, now_text: Callable[[], str] = now_text, timeout: float = 120.0)`; `start(self, conversation_id: int, turn: Turn, base_url: str | None) -> Reply` (chạy worker trong `threading.Thread(daemon=True)`).
  - `class Reply: get(self, timeout: float) -> dict | None` (None = chưa có gì trong `timeout` giây); `stop(self) -> None` (idempotent); `join(self, timeout: float) -> None` (cho test).
  - Sự kiện trong hàng đợi: `{"t": str}` mảnh chữ; kết thúc đúng một trong `{"done": True, "content": str}`, `{"error": BUSY_TEXT}`, `{"stopped": True}`.
  - Worker (message_id `f"web-{uuid4().hex}"`):
    1. `pm`: `ctx = assistant.prepare(question, mid, [q for q, _ in history], base_url)`; nếu `ctx["kind"] == "clarify"` → `content = assistant.finish(mid, "")`, `save`, đẩy `done`, xong (không gọi Ollama). Lỗi khi prepare → `error`, không lưu. `free`: không gọi Assistant, prompt `FREE_PROMPT`, context None.
    2. `client.stream("POST", url, json={"model", "messages", "stream": True, "options": {"temperature": 0.3}}, timeout)`; mỗi dòng JSON: mảnh = `obj["message"]["content"]`, khác rỗng thì gom và đẩy `t`; `obj.get("done")` → thoát. Trước mỗi dòng kiểm cờ dừng.
    3. Dừng: đóng stream, `pm` thì `finish(mid, "")`, lưu `"".join(buf).strip() or STOPPED_TEXT`, đẩy `stopped`.
    4. Lỗi (`httpx.HTTPError`, `ValueError`, `KeyError`, `TypeError`, mã HTTP lỗi): `pm` thì `finish(mid, "")`; đẩy `error`; không lưu.
    5. Xong: `final = assistant.finish(mid, full)` nếu `pm`, không thì `full`; `save(cid, final)` rồi mới đẩy `done` (để frontend tải lại thấy tin). `save` ném lỗi → log cảnh báo (không nội dung), vẫn đẩy `done`.

- [ ] **Step 1: Viết test** với `FakeAssistant` (như `tests/test_zalo_chat.py`, thêm `kind="clarify"`), Ollama giả bằng `httpx.MockTransport` trả body NDJSON, `save` ghi vào list:

```python
def _ndjson(*pieces, done=True): ...  # các dòng {"message":{"content":p},"done":false} + {"done":true}

def test_pm_streams_tokens_then_done_with_finish():   # sự kiện t "Kiểm ", t "tra" rồi done content == finish(...) ; save đúng 1 lần với bản cuối
def test_request_body():                              # stream True, temperature 0.3, model, system = pm_prompt + now + context
def test_free_mode_skips_assistant():                 # prepared == [], system bắt đầu bằng FREE_PROMPT, history 10 lượt đi kèm
def test_clarify_skips_ollama():                      # handler không được gọi; done content == câu hỏi lại; save 1 lần
def test_midstream_error_saves_nothing():             # transport trả 2 dòng rồi ném httpx.ReadError → t, t, error BUSY_TEXT; save == []; finished == [(mid, "")]
def test_http_500_is_error():                         # 500 → error, save == []
def test_stop_saves_partial():                        # stream chặn sau mảnh đầu (Event trong generator body), gọi stop() → stopped; save == [(cid, "Kiểm")]; finish(mid,"")
def test_stop_before_any_token_saves_placeholder():   # save == [(cid, "(đã dừng)")]
def test_save_failure_still_done():                   # save ném PoolTimeout → vẫn done
```

- [ ] **Step 2: Chạy** `.venv/Scripts/python -m pytest tests/test_webchat_reply.py tests/test_zalo_chat.py -q` → Expected: test mới FAIL (chưa có module), test Zalo PASS.
- [ ] **Step 3: Tách `build_messages`** trong `pmai/zalo/chat.py`; chạy `tests/test_zalo_chat.py` → Expected: PASS.
- [ ] **Step 4: Cài đặt** `reply.py` theo Interfaces.
- [ ] **Step 5: Chạy** cả hai file → Expected: PASS; cả bộ pass.
- [ ] **Step 6: Commit** `pmai/webchat/reply.py pmai/zalo/chat.py tests/test_webchat_reply.py` — `"webchat: sinh câu trả lời có stream, dừng, hỏi lại"`.

### Task 4: API `/api/web/*` cho trò chuyện (PM-AI)

**Files:**
- Create: `pmai/webchat/routes.py`, `tests/test_webchat_api.py`
- Modify: `pmai/web/app.py`

**Interfaces:**
- Consumes: Task 1–3.
- Produces:
  - `create_app(..., web_auth: Pms2Auth | None = None, chat_client: httpx.Client | None = None)` — mặc định `Pms2Auth(settings.pms2_url)`; `chat_client` truyền vào `ReplyEngine` (pm_prompt = `PROMPT_FILE` của `pmai.preset`, đọc một lần lúc tạo app).
  - `pmai/webchat/routes.py`: `class WebError(Exception): __init__(self, status: int, code: str, message: str)`; `make_router(settings, pool, auth: Pms2Auth, engine: ReplyEngine) -> APIRouter` (prefix `/api/web`); `class WebCors(CORSMiddleware)` chỉ xử lý request có path bắt đầu `/api/web/` (còn lại chuyển thẳng `self.app`), cấu hình `allow_origins=settings.web_origins, allow_credentials=True, allow_methods=["GET","POST","PATCH","DELETE"], allow_headers=["Content-Type","X-PMS2"]`.
  - Handler trong `create_app`: `WebError` → `JSONResponse({"code","message"}, status)`; `AuthUnavailable` → 503 `auth_unavailable` "Không kiểm tra được đăng nhập (FCT System không phản hồi)"; handler `PoolTimeout` có sẵn: path `/api/web/` → 503 JSON `busy`, còn lại giữ trang `busy.html`.
  - Dependency: `web_user` (401 `not_logged_in` / 403 `screen_account` / 403 `must_change_password`) → `chat_user` (403 `forbidden` nếu không xem `pmai/chat`); `csrf` (403 `csrf` nếu `X-PMS2 != "1"`) gắn vào mọi POST/PATCH/DELETE.
  - Endpoints (JSON camelCase):
    - `GET /me` → `{username, fullName, canChat, canZalo, isAdmin}` (chỉ cần `web_user`)
    - `GET /conversations?q=` → `[{id, title, mode, updatedAt}]`
    - `POST /conversations {mode}` → 201 `{id, title, mode, updatedAt}`; mode sai → 400 `bad_mode`
    - `PATCH /conversations/{id} {title}` → 204; title strip rỗng hoặc > 100 → 400 `bad_title`; không thuộc → 404 `not_found`
    - `DELETE /conversations/{id}` → 204 / 404
    - `GET /conversations/{id}/messages` → `[{id, role, content, createdAt}]` / 404
    - `POST /conversations/{id}/messages {content, host}` → stream; content strip rỗng hoặc > 4000 → 400 `bad_content`
    - `POST /conversations/{id}/regenerate {host}` → stream; không có câu hỏi → 404
  - Stream: `StreamingResponse(media_type="application/x-ndjson", headers={"Cache-Control": "no-store"})` từ async generator: lặp `ev = await anyio.to_thread.run_sync(reply.get, 0.5)`; `None` thì kiểm `await request.is_disconnected()` (đúng → thoát); gửi `json.dumps(ev, ensure_ascii=False) + "\n"` cho `t/done/error`; thoát sau `done/error/stopped`; `finally: reply.stop()`.
  - `base_url`: `host` trong body khớp hostname của một origin trong `settings.web_origins` → `f"http://{host}:8082"`; không thì `settings.public_url`.
  - Mọi thao tác DB trong route là `with pool.connection()` ngắn **trước** khi tạo `StreamingResponse`; `save` của engine tự mở kết nối ngắn (`store.add_message`).

- [ ] **Step 1: Viết test** `tests/test_webchat_api.py`. Fixture: `pool` (max_size=1), `FakeAuth` (`me(cookie)` trả dict theo cookie `pms2_auth=u1|u2|screen|must|noperm`, `pms2_auth=down` ném `AuthUnavailable`), Ollama giả qua `chat_client`, `TestClient(create_app(SETTINGS, pool=pool, web_auth=FakeAuth(), chat_client=..., assistant=FakeAssistant()))`, header mặc định `{"X-PMS2": "1"}`. Helper `stream_lines(resp) -> list[dict]`.

```python
def test_requires_login():                      # không cookie → 401 {"code":"not_logged_in", ...}
def test_screen_and_must_change_blocked():      # 403 screen_account / must_change_password
def test_needs_pmai_chat_permission():          # noperm → 403 forbidden ; /me vẫn 200 canChat False
def test_auth_unavailable_is_503_json():        # 503 code auth_unavailable
def test_csrf_required_on_writes():             # POST /conversations thiếu X-PMS2 → 403 csrf
def test_cors_only_on_web_api():                # OPTIONS /api/web/conversations Origin http://10.7.12.61:3000 → allow-origin + allow-credentials true; Origin lạ → không có allow-origin; OPTIONS /cases không có header CORS
def test_conversation_crud():                   # tạo → list → PATCH title → 204 → DELETE → list rỗng; title 101 ký tự → 400 bad_title
def test_send_streams_and_saves():              # lines t... + done; GET messages → [user, assistant(content == done.content)]; title đổi theo câu hỏi
def test_bad_content_400():                     # "   " và 4001 ký tự
def test_base_url_from_allowed_host_only():     # host "10.7.12.61" → prepare nhận "http://10.7.12.61:8082"; host "evil" → SETTINGS.public_url
@pytest.mark.parametrize("call", [...])         # GET messages, PATCH, DELETE, POST messages, POST regenerate
def test_other_users_conversation_is_404(call): # u2 trên cuộc của u1 → 404; dữ liệu u1 không đổi
def test_regenerate_after_error():              # Ollama lỗi lần 1 → error, messages chỉ có user; regenerate (Ollama OK) → done, messages [user, assistant]
def test_list_works_while_reply_streams():      # Ollama giả chặn bằng threading.Event; mở stream trong thread; trong lúc chặn GET /conversations → 200 (pool 1 kết nối); rồi thả Event
def test_disconnect_stops_reply():              # thay engine bằng engine giả ghi lại stop(); đóng response sau dòng đầu → stop() được gọi
def test_pool_timeout_json_on_web_api():        # monkeypatch store.list_conversations ném PoolTimeout → 503 code busy
```

- [ ] **Step 2: Chạy** `.venv/Scripts/python -m pytest tests/test_webchat_api.py -q` → Expected: FAIL (chưa có route).
- [ ] **Step 3: Cài đặt** `routes.py` + nối vào `create_app` (`app.add_middleware(WebCors, ...)`, `app.include_router(...)`, handler lỗi).
- [ ] **Step 4: Chạy** lại → Expected: PASS; cả bộ pass (test `test_web.py` cũ không đổi hành vi).
- [ ] **Step 5: Commit** `pmai/webchat/routes.py pmai/web/app.py tests/test_webchat_api.py` — `"webchat: API trò chuyện cho FCT System"`.

### Task 5: API Zalo theo mã nhân viên, bỏ trang /zalo cũ (PM-AI)

**Files:**
- Modify: `pmai/webchat/routes.py`, `pmai/web/app.py`, `pmai/web/templates/base.html`, `pmai/zalo/bot.py`, `pmai/zalo/runner.py`, `README.md`, `.env.example`, `tests/test_web.py`, `tests/test_zalo_bot.py`, `tests/test_webchat_api.py`
- Delete: `pmai/web/templates/zalo.html`

**Interfaces:**
- Consumes: `pmai.zalo.store` (`link_of`, `link_by_code`, `set_alerts`, `unlink`, `all_links`), `web_user` + `csrf` (Task 4).
- Produces:
  - Dependency `zalo_user` = `web_user` + xem `pmai/zalo` (403 `forbidden`). Định danh = `me["username"]` (ghi vào cột `user_email`).
  - `GET /api/web/zalo` → `{link: {displayName, alerts, linkedAt} | null, links: [{chatId, displayName, user, alerts, linkedAt}] | null}` (`links` chỉ khi `isAdmin`)
  - `POST /api/web/zalo/link {code}` → 200 `{displayName}`; sai/hết hạn → 400 `bad_code` "Mã không đúng hoặc đã hết hạn. Nhắn bất kỳ cho bot Zalo để lấy mã mới."
  - `POST /api/web/zalo/alerts {on: bool}` → 204 (chưa liên kết → 404 `not_linked`); `POST /api/web/zalo/unlink` → 204
  - `POST /api/web/zalo/admin-unlink {chatId}` → 204; không `isAdmin` → 403 `forbidden`
  - `Bot.__init__(self, pool, api, chatter, public_url: str, link_url: str, clock=...)`; tin mã liên kết: `f"Mã liên kết PM-AI: {code} (hết hạn sau 10 phút). Đăng nhập FCT System → PM-AI → Cài đặt Zalo và nhập mã này: {link_url}"`. `HELP` đổi "như trên Open WebUI" → "như trên trang Trợ lý của FCT System". `runner.start` truyền `settings.zalo_link_url`.
  - Bỏ 5 route `/zalo*` HTML, link "Zalo" trong `base.html`, file `zalo.html`.

- [ ] **Step 1: Viết/đổi test**: trong `tests/test_webchat_api.py` thêm `test_zalo_link_flow` (issue_code → link → GET thấy displayName, `user_email` trong DB == "u1"), `test_zalo_bad_code_400`, `test_zalo_toggle_and_unlink`, `test_zalo_admin_only` (u1 không admin → links null, admin-unlink 403; admin thấy links và gỡ được), `test_zalo_needs_permission`, `test_zalo_writes_need_csrf`. Trong `tests/test_web.py` thay các test `/zalo` cũ bằng `test_old_zalo_pages_gone` (`GET /zalo` → 404 khi đã đăng nhập). Trong `tests/test_zalo_bot.py` cập nhật test tin mã liên kết để kiểm `link_url` có trong tin và không còn `/zalo` của public_url.
- [ ] **Step 2: Chạy** `.venv/Scripts/python -m pytest tests/test_webchat_api.py tests/test_web.py tests/test_zalo_bot.py -q` → Expected: test mới FAIL.
- [ ] **Step 3: Cài đặt** theo Interfaces; README mục Zalo: bước 5 đổi thành "vào **FCT System → PM-AI → Cài đặt Zalo** nhập mã", ghi chú người nghỉ việc: admin gỡ ở trang đó; thêm `PMAI_WEB_ORIGINS`, `PMAI_ZALO_LINK_URL` vào `.env.example` (để trống = mặc định).
- [ ] **Step 4: Chạy** cả bộ `.venv/Scripts/python -m pytest -q` → Expected: toàn bộ pass.
- [ ] **Step 5: Commit** các file trên (dùng `git rm -- pmai/web/templates/zalo.html` cho file xóa) — `"zalo: liên kết theo tài khoản FCT System, bỏ trang /zalo cũ"`.

### Task 6: Quyền và module PM-AI (PMSystem2)

**Files:**
- Modify: `backend/Auth/Permissions.cs`, `frontend/src/modules.js`, `frontend/src/auth/permissions.js`, `frontend/src/auth/permissions.test.mjs`, `tests/AuthChecks/PermissionChecks.cs`

**Interfaces:**
- Produces:
  - `Permissions.Pages` thêm cuối: `new("pmai/chat", "Trợ Lý AI", "pmai", false)`, `new("pmai/zalo", "Cài Đặt Zalo", "pmai", false)`.
  - `modules.js` thêm module (trước `admin`): `{ id: 'pmai', title: 'PM-AI', description: 'Trợ lý AI cho nhân viên PM: hỏi số liệu NTF/Re-test, tra sự cố, nhận trả lời qua Zalo.', icon: Bot, gradient: 'from-violet-600 to-indigo-600', color: 'text-violet-700', screenHidden: true, groups: [{ label: 'Trợ lý AI', items: [{ id: 'pmai/chat', label: 'Trợ Lý', icon: MessageSquare, ... }, { id: 'pmai/zalo', label: 'Cài Đặt Zalo', icon: Smartphone, ... }] }] }` (màu violet theo mẫu các item khác).
  - `visibleModules`: bỏ module có `screenHidden` khi `me?.kind === 'screen'` (tài khoản màn hình được xem mọi trang nên phải chặn ở đây).

- [ ] **Step 1: Viết test**: `permissions.test.mjs` thêm `pmai_module_hidden_for_screen_accounts` (me `{kind:'screen', permissions:{'pmai/chat':'view'}}` → không có module pmai; me `{kind:'user', permissions:{'pmai/chat':'view'}}` → có, chỉ item `pmai/chat`). `PermissionChecks.cs` thêm `c.True(Permissions.IsKnown("pmai/chat") && Permissions.IsKnown("pmai/zalo"), "pmai_pages_declared")`.
- [ ] **Step 2: Chạy** `cd frontend && npm test` → Expected: test mới FAIL. `powershell -File tests/AuthChecks/test-pg.ps1; dotnet run --project tests/AuthChecks -- permissions` → Expected: FAIL `pmai_pages_declared`.
- [ ] **Step 3: Cài đặt** theo Interfaces.
- [ ] **Step 4: Chạy** `npm test` → Expected: tất cả pass. `dotnet run --project tests/AuthChecks` (tất cả nhóm) → Expected: `ALL CHECKS PASSED` (gồm `pages_match_modules_js`).
- [ ] **Step 5: Commit** 5 file — `"pmai: quyền trang và module PM-AI"`.

### Task 7: Dịch vụ PM-AI và hàm thuần (PMSystem2 frontend)

**Files:**
- Create: `frontend/src/services/pmai.js`, `frontend/src/components/pmai/chatUtils.js`, `frontend/src/components/pmai/chatUtils.test.mjs`

**Interfaces:**
- Produces:
  - `pmai.js`: `PMAI_ORIGIN = \`http://${host}:${import.meta.env?.VITE_PMAI_PORT || '8082'}\``; `PmaiApi = { me, conversations(q), create(mode), rename(id, title), remove(id), messages(id), zalo(), zaloLink(code), zaloAlerts(on), zaloUnlink(), zaloAdminUnlink(chatId) }` dùng `api` axios có sẵn (URL tuyệt đối `${PMAI_ORIGIN}/api/web/...`, `.then(r => r.data)`); `streamReply({ conversationId, content, regenerate = false, signal, onEvent }) -> Promise<void>` — `fetch` POST `/messages` hoặc `/regenerate`, `credentials: 'include'`, headers `Content-Type: application/json`, `X-PMS2: 1`, body `{ content, host: window.location.hostname }`; `!res.ok` → ném `Error` có `.status`, `.code` từ JSON (401 thì phát `pms2:unauthorized`); đọc `res.body.getReader()` + `TextDecoder('utf-8')` với `{ stream: true }` đưa vào `createNdjsonParser`. `AbortError` khi `signal` hủy → trả về bình thường.
  - `chatUtils.js`:
    - `groupConversations(list, now = new Date()) -> [{ label, items }]` — nhãn `'Hôm nay'` (cùng ngày lịch máy người dùng), `'7 ngày qua'` (từ 7 ngày trước 0h hôm nay), `'Cũ hơn'`; giữ thứ tự vào; bỏ nhóm rỗng.
    - `createNdjsonParser(onEvent) -> { push(text), end() }` — giữ phần dòng dở; bỏ dòng trống; dòng JSON hỏng → `onEvent({ error: 'Phản hồi không hợp lệ từ trợ lý' })`; `end()` xử lý phần còn lại.
    - `shouldShowBubble(me, tab) -> boolean` — `me && me.kind !== 'screen' && canView(me, 'pmai/chat') && tab !== 'pmai/chat'`.

- [ ] **Step 1: Viết test** `chatUtils.test.mjs`: `groups_by_day` (now cố định 2026-12-20 10:00 local; mục 08:00 hôm nay, 2026-12-15, 2026-12-01 → 3 nhóm đúng nhãn và thứ tự), `ndjson_parser_handles_split_chunks` (push `'{"t":"Kiể'`, `'m"}\n{"t'`, `'":"tra"}\n'` → `[{t:'Kiểm'},{t:'tra'}]`; `end()` với `'{"done":true}'` không xuống dòng → thêm done), `ndjson_parser_reports_bad_line`, `bubble_visibility` (screen false; không quyền false; tab pmai/chat false; user có view true).
- [ ] **Step 2: Chạy** `npm test` → Expected: FAIL (module chưa có).
- [ ] **Step 3: Cài đặt** hai file. (`pmai.js` không có test node vì dùng `import.meta.env`/`fetch`; được kiểm ở bước trình duyệt.)
- [ ] **Step 4: Chạy** `npm test` → Expected: pass hết.
- [ ] **Step 5: Commit** 3 file — `"pmai: dịch vụ gọi PM-AI và hàm thuần"`.

### Task 8: Trang Trợ lý (PMSystem2 frontend)

**Files:**
- Create: `frontend/src/components/pmai/Markdown.jsx`, `frontend/src/components/pmai/useConversation.js`, `frontend/src/components/pmai/ChatView.jsx`, `frontend/src/components/pmai/ChatPage.jsx`
- Modify: `frontend/package.json`, `frontend/package-lock.json`, `frontend/src/App.jsx`, `frontend/src/components/Header.jsx`

**Interfaces:**
- Consumes: Task 7.
- Produces:
  - `npm install react-markdown remark-gfm` (bản hỗ trợ React 19; nếu xung đột peer thì dùng bản tương đương và ghi ruling).
  - `Markdown({ text })`: `react-markdown` + `remark-gfm`; bảng có khung và cuộn ngang; ảnh `max-w-full`; link `target="_blank" rel="noreferrer"`; không bật HTML thô.
  - `useConversation(conversationId) -> { messages, loading, sending, error, send(text), stop(), regenerate(), reload() }` — tải tin khi id đổi; `send` thêm ngay tin user + tin assistant rỗng, nối `t` vào tin assistant, `done` thay bằng `content`, `error` hiện lỗi và bỏ tin assistant tạm; `stop()` hủy `AbortController` rồi `reload()` sau 300 ms (server đã lưu phần dở); gọi callback `onChanged` (tham số thứ 2 tùy chọn) sau `done` để danh sách cuộc tải lại.
  - `ChatView({ conversationId, compact = false, onChanged })`: danh sách tin (user phải, assistant trái qua `Markdown`), nút Chép (clipboard) mỗi câu trả lời, Trả lời lại ở câu trả lời cuối khi không đang gửi, ô nhập (Enter gửi, Shift+Enter xuống dòng, tắt khi đang gửi), nút Dừng khi đang gửi, tự cuộn xuống cuối.
  - `ChatPage()`: cột trái (Cuộc mới, ô tìm có debounce 300 ms, nhóm theo `groupConversations`, đổi tên tại chỗ, xóa có `window.confirm`); cuộc mới chưa có tin hiện chọn chế độ "PM - Trợ lý" / "Hỏi tự do" (tạo cuộc khi gửi tin đầu với chế độ đã chọn); lúc mở đọc và xóa `sessionStorage['pmai.openConversation']` để mở cuộc đó.
  - `App.jsx`: `{shownTab === 'pmai/chat' && <ChatPage />}`; `sectionLabel` coi `pmai/` như `admin/`. `Header.jsx`: `TAB_DETAILS.pmai = { title: 'PM-AI', icon: Bot, color: 'text-violet-700' }`.

- [ ] **Step 1: Cài thư viện** `cd frontend && npm install react-markdown remark-gfm` → Expected: thêm vào `dependencies`, không lỗi peer.
- [ ] **Step 2: Viết các component** theo Interfaces (logic tách được đã có test ở Task 7).
- [ ] **Step 3: Kiểm** `npm test` → pass; `npx oxlint src/components/pmai src/App.jsx src/components/Header.jsx` → không lỗi; `npx vite build --outDir C:/Users/Administrator/AppData/Local/Temp/claude/s/374636437649/scratchpad/pmai-build` → build thành công.
- [ ] **Step 4: Commit** các file trên — `"pmai: trang Trợ lý kiểu Open WebUI"`.

### Task 9: Bong bóng chat, Cài đặt Zalo, tài liệu triển khai (PMSystem2)

**Files:**
- Create: `frontend/src/components/pmai/ChatBubble.jsx`, `frontend/src/components/pmai/ZaloSettings.jsx`, `docs/deploy-pmai.md`
- Modify: `frontend/src/App.jsx`

**Interfaces:**
- Consumes: Task 7–8.
- Produces:
  - `ChatBubble({ activeTab })`: ẩn khi `!shouldShowBubble(me, activeTab)`; nút tròn `fixed bottom-6 right-6` icon `MessageCircle`; mở khung ~380×520 chứa `ChatView compact`; cuộc của bong bóng lưu ở `sessionStorage['pmai.bubbleConversation']`, chưa có thì tạo cuộc chế độ `pm` khi gửi tin đầu; nút ⤢ đặt `sessionStorage['pmai.openConversation'] = id` rồi `window.location.hash = 'pmai/chat'`; nút ✕ đóng; nút "Cuộc mới".
  - `ZaloSettings()`: chưa liên kết → hướng dẫn "Nhắn bất kỳ cho bot Zalo để nhận mã 6 số" + ô nhập mã + nút Liên kết (lỗi 400 hiện message); đã liên kết → tên Zalo, công tắc nhận cảnh báo, nút Bỏ liên kết (confirm); `isAdmin` → bảng mọi liên kết (người dùng, tên Zalo, cảnh báo, ngày) + nút Gỡ (confirm).
  - `App.jsx`: `{shownTab === 'pmai/zalo' && <ZaloSettings />}` và `<ChatBubble activeTab={activeTab} />` một lần ở cuối layout.
  - `docs/deploy-pmai.md`: các bước theo mục "Triển khai" cuối plan này.

- [ ] **Step 1: Viết component + doc** theo Interfaces.
- [ ] **Step 2: Kiểm** `npm test`, `npx oxlint src/components/pmai src/App.jsx`, `npx vite build --outDir C:/Users/Administrator/AppData/Local/Temp/claude/s/374636437649/scratchpad/pmai-build` → Expected: pass / không lỗi / build thành công.
- [ ] **Step 3: Commit** — `"pmai: bong bóng chat, cài đặt Zalo, hướng dẫn triển khai"`.

---

## Kiểm tra trên trình duyệt (sau Task 9, trước review cuối)

Dựng như đợt đăng nhập: cluster PG tạm 127.0.0.1:5441 DB `pms2_smoke` cho backend smoke (:5930 máy / :5940 web) và PM-AI chạy thử trên cổng 8092 với DB test PM-AI (cổng 5439) — `PMAI_PMS2_URL=http://127.0.0.1:5940`, `PMAI_WEB_ORIGINS=http://localhost:3910`, Ollama thật :11434 (chỉ vài câu hỏi). Frontend dev `VITE_API_PORT=5940 VITE_PMAI_PORT=8092 npx vite --port 3910`.

Kiểm (chrome-devtools): đăng nhập user có `pmai/chat` → module PM-AI hiện; tạo cuộc PM, hỏi "NTF hôm nay" → chữ chạy, bảng hiện cuối; Dừng giữa chừng → tin lưu phần dở; Trả lời lại; đổi tên, tìm, xóa; chế độ Hỏi tự do; bong bóng ở trang Dashboard, ⤢ mở đúng cuộc; tài khoản không quyền → không có module, không có bong bóng; Cài đặt Zalo liên kết bằng mã tạo qua `store.issue_code` trong DB test. Expected: không lỗi console, không request 4xx/5xx ngoài các ca cố ý. Dừng mọi tiến trình đã khởi động (theo PID) và `pg_ctl stop` cluster tạm sau khi xong.

## Triển khai (bước riêng — hỏi anh trước khi làm)

1. Kiểm `SELECT count(*) FROM ai.zalo_links` = 0 (> 0 → dừng, báo anh).
2. `db/006_web_chat.sql` bằng `pmai_app` (lấy DSN từ `.env`, không in mật khẩu).
3. PM-AI: merge/checkout nhánh đã duyệt trong thư mục chạy dịch vụ, restart `pmai-web`; kiểm `OPTIONS /api/web/conversations` với Origin :3000 trả header CORS, `GET /api/web/me` không cookie → 401.
4. PMSystem2 backend: `deploy-backend.ps1` (dừng task `PMSystem2-Backend-Prod` trước để không khóa DLL), kiểm `/api/auth/permissions` có `pmai/chat`.
5. Frontend: sao lưu `dist`, build vào `dist` bằng quy trình deploy đã dùng, kiểm :3000 trên 3 địa chỉ.
6. Anh vào Nhóm Quyền cấp `pmai/chat`, `pmai/zalo` cho các nhóm PM.
