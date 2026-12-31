"""
CadTranslate mock translation API (OpenAI-compatible + DeepL + custom echo) for local tests.
Run: python mock_server.py 18080
Endpoints:
  GET  /v1/models
  GET  /mymemory/get            (MyMemory; checks the source and target codes)
  POST /v1/chat/completions   (OpenAI chat; detects JSON array input for batch; 'PING' for test)
  POST /v1/messages           (Anthropic Messages)
  POST /deepl/v2/translate    (DeepL-like: {"translations":[{"text":...}]})
  POST /echo                  (custom template: {"text":..., "target":...} -> {"data":{"result":...}})
"""
import json, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit
import time

CAMERA_ZH = "带云台的网络摄像机"
CAMERA_EN = "Network camera with pan/tilt"

# 词典式的“翻译”：给每个英文词加中文前缀，保持 JSON 结构与 [[N]] 标记，足以验证流程
def fake_translate(text):
    if text == "你好":
        return "你好（测试连接成功）"
    t = text
    # 尽量保持 [[0]] 标记和 JSON 原样，只把字母词替换成 中[词]
    out = []
    word = []
    def flush():
        if word:
            w = "".join(word)
            out.append("译[" + w + "]")
            word.clear()
    for ch in t:
        if ch.isalpha() and ch.isascii():
            word.append(ch)
        else:
            flush()
            out.append(ch)
    flush()
    return "".join(out)

def chat_translation(user, system, model):
    array_marker = "Input array:\n" if "Input array:\n" in user else "输入数组：\n"
    request = user.partition(array_marker)[2]
    english = ("英语" in system or "English" in system) and ("英语" in user or "English" in user) and model != "mock-echo"

    def translate(text):
        return CAMERA_EN if text == CAMERA_ZH and english else fake_translate(text)

    if request:
        return json.dumps([translate(text) for text in json.loads(request)], ensure_ascii=False)
    if "Text:\n" in user:
        text = user.split("Text:\n", 1)[1].strip("\n")
    elif "<待翻译>" in user:
        text = user.split("<待翻译>", 1)[1].replace("</待翻译>", "").strip("\n")
    else:
        text = user.strip()
    return translate(text)

class H(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        pass
    def _send(self, code, obj):
        b = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(b)))
        self.end_headers()
        self.wfile.write(b)
    def do_GET(self):
        if self.path.startswith("/v1/models"):
            self._send(200, {"object": "list", "data": [
                {"id": "mock-chat", "object": "model"},
                {"id": "mock-chat-pro", "object": "model"},
            ]})
            return
        if self.path.startswith("/custom/models"):
            self._send(200, {"models": [{"name": "custom-alpha"}, {"id": "custom-beta"}]})
            return
        url = urlsplit(self.path)
        if url.path == "/mymemory/get":
            params = parse_qs(url.query)
            if params.get("q") == [CAMERA_ZH] and params.get("langpair") == ["zh-CN|en"]:
                self._send(200, {"responseStatus": 200, "responseData": {"translatedText": CAMERA_EN}})
            else:
                self._send(200, {"responseStatus": 400, "responseDetails": "Unexpected q or langpair"})
            return
        self._send(404, {"error": {"message": "not found"}})
    def do_POST(self):
        n = int(self.headers.get("Content-Length", "0"))
        raw = self.rfile.read(n)
        try:
            body = json.loads(raw.decode("utf-8")) if raw else {}
        except Exception:
            body = {}
        if self.path in ("/v1/chat/completions", "/v1/messages"):
            msgs = body.get("messages", [])
            user = msgs[-1]["content"] if msgs else ""
            system = body.get("system", next((m["content"] for m in msgs if m["role"] == "system"), ""))
            if body.get("model") == "mock-slow":
                time.sleep(1.5)
            if body.get("model") == "mock-fail":
                self._send(503, {"error": {"message": "intentional mock failure"}})
                return
            content = chat_translation(user, system, body.get("model"))
            if self.path == "/v1/messages":
                self._send(200, {"content": [{"type": "text", "text": content}]})
                return
            self._send(200, {"id": "chatcmpl-mock", "object": "chat.completion",
                             "choices": [{"index": 0, "message": {"role": "assistant", "content": content}, "finish_reason": "stop"}],
                             "usage": {"prompt_tokens": 10, "completion_tokens": 10, "total_tokens": 20},
                             "model": body.get("model", "mock")})
            return
        if self.path.startswith("/deepl/"):
            texts = body.get("text", [])
            self._send(200, {"translations": [{"detected_source_language": "EN", "text": fake_translate(t)} for t in texts]})
            return
        if self.path.startswith("/echo"):
            mt = fake_translate(str(body.get("text", "")))
            self._send(200, {"data": {"result": mt}})
            return
        self._send(404, {"error": {"message": "not found"}})

if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 18080
    srv = ThreadingHTTPServer(("127.0.0.1", port), H)
    print("mock listening on", port, flush=True)
    srv.serve_forever()
