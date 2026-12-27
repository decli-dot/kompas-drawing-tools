"""Local intake of a KOMPAS support message. Never executes or opens CAD files."""
import argparse
import base64
import email
import email.policy
import hashlib
import html
import http.cookiejar
import io
import json
import re
import stat
import sys
import urllib.error
import urllib.parse
import urllib.request
import zipfile
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1] / ".vs" / "support-inbox"
LIMIT = 100_000_000
MAX_ARCHIVE = 112_000_000
SUFFIXES = {".a3d", ".m3d", ".txt", ".png", ".jpg", ".jpeg", ".kdtmap"}
RECEIPT = re.compile(
    r"https://filebin\.net/([a-f0-9]{32})\s+Пароль ZIP \(AES-256\)\s+([a-zA-Z0-9_-]{32})"
    r"\s+Откройте архив в 7-Zip и распакуйте вложенный Assembly\.zip\.\s+SHA-256\s+([0-9a-f]{64})\b"
)


def ticket_fields(body):
    """Only emit the public verifier and submission ID. Legacy reports have neither."""
    if "KDT-KEY:" not in body and "KDT-MSG:" not in body:
        return None
    marker = re.search(r"(?<![\w-])KDT-KEY:\s*([0-9a-f]{64})\s+KDT-MSG:\s*([0-9a-f]{32})(?!\w)", body)
    if not marker or body.count("KDT-KEY:") != 1 or body.count("KDT-MSG:") != 1:
        raise ValueError("Неоднозначные поля обращения. Требуется проверка.")
    return {"hash": marker[1], "event": marker[2]}


def registration_plan(message_id, ticket, rows, processed):
    """Use one snapshot of journal columns A, K, L. Only the receiver assigns numbers."""
    highest = 4
    numbers = set()
    match = None
    event = ticket["event"] if ticket else message_id
    digest = ticket["hash"] if ticket else ""

    def sequence(number):
        if not isinstance(number, str) or not re.fullmatch(r"KDT-[0-9]{4,9}", number):
            raise ValueError("Некорректный номер в журнале.")
        return int(number[4:])

    for row in rows:
        if not isinstance(row, list) or len(row) != 3 or any(not isinstance(v, str) for v in row):
            raise ValueError("Ожидались столбцы A, K и L.")
        if not any(row):
            continue
        number, key, last_event = row
        index = sequence(number)
        if index in numbers:
            raise ValueError("Номер повторяется в журнале.")
        numbers.add(index)
        highest = max(highest, index)
        if last_event == event and digest != key:
            raise ValueError("Идентификатор отправки привязан к другому обращению.")
        if (digest and digest == key) or last_event == event:
            if match:
                raise ValueError("Найдено несколько обращений с этим ключом.")
            match = {"action": "repeat" if last_event == event else "supplement", "number": number}

    for previous_id, entry in processed.items():
        if entry.get("ticket"):
            highest = max(highest, sequence(entry["ticket"]))
        if previous_id == message_id or entry.get("event") == event:
            if not match or match["number"] != entry.get("ticket"):
                raise ValueError("Идентификатор отправки расходится с локальным журналом.")
            match["action"] = "repeat"
    if match:
        return match
    if highest >= 999999999:
        raise ValueError("Исчерпан диапазон номеров.")
    return {"action": "register", "number": f"KDT-{highest + 1:04d}"}


def message_text(message):
    text = message.get_body(preferencelist=("plain", "html"))
    body = text.get_content() if text else ""
    if text and text.get_content_type() == "text/html":
        body = html.unescape(re.sub("<[^>]*>", " ", body))
    return body


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def download(bin_id):
    """Filebin's verification cookie and one short-lived HTTPS storage redirect."""
    client = urllib.request.build_opener(
        NoRedirect(), urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    url = f"https://filebin.net/{bin_id}/assembly.zip"
    redirected = False
    for _ in range(3):
        try:
            with client.open(url, timeout=120) as response:
                if response.status != 200:
                    raise ValueError("Сервис не подтвердил загрузку.")
                if response.headers.get_content_type() == "text/html" and not redirected:
                    continue
                archive = response.read(MAX_ARCHIVE + 1)
                if len(archive) > MAX_ARCHIVE:
                    raise ValueError("Превышен предел архива.")
                return archive
        except urllib.error.HTTPError as exc:
            if redirected or exc.code != 302:
                raise ValueError(f"Filebin HTTP {exc.code}") from None
            target = exc.headers.get("Location", "")
            parts = urllib.parse.urlsplit(target)
            host = parts.hostname or ""
            if (parts.scheme != "https" or parts.username is not None or parts.port not in (None, 443)
                    or not host.endswith((".filebin.net", ".amazonaws.com"))):
                raise ValueError("Неизвестный адрес хранилища.")
            url, redirected = target, True
    raise ValueError("Filebin не выдал архив.")


def unpack_envelope(payload, password, digest):
    if len(payload) > MAX_ARCHIVE or hashlib.sha256(payload).hexdigest() != digest:
        raise ValueError("Контрольная сумма не совпала.")
    sys.path.insert(0, str(ROOT / "libs"))
    import pyzipper  # Install pyzipper into .vs/support-inbox/libs on the receiver only.
    with pyzipper.AESZipFile(io.BytesIO(payload)) as outer:
        if outer.namelist() != ["Assembly.zip"]:
            raise ValueError("Неожиданная структура внешнего архива.")
        entry = outer.infolist()[0]
        if entry.file_size > MAX_ARCHIVE or entry.wz_aes_strength != 3 or not entry.flag_bits & 1:
            raise ValueError("Ожидался архив AES-256.")
        with outer.open(entry, pwd=password.encode("ascii")) as source:
            inner = source.read(MAX_ARCHIVE + 1)
            if len(inner) != entry.file_size or source.read(1):
                raise ValueError("Неверная длина внутреннего архива.")
    return inner


def safe_name(name):
    name = name.replace("\\", "/")
    path = PurePosixPath(name)
    if (not name or len(name) > 1024 or path.is_absolute() or path.suffix.lower() not in SUFFIXES
            or any(seg in ("", ".", "..") or seg.endswith((" ", ".")) or len(seg) > 255
                   or re.search(r'[<>:"|?*\x00-\x1f\u202a-\u202e\u2066-\u2069]', seg)
                   or re.match(r"^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)", seg, re.I)
                   for seg in name.split("/"))):
        raise ValueError("Недопустимое имя или тип файла.")
    return path


class Intake:
    def __init__(self):
        self.items = {}
        self.names = set()
        self.total = 0

    def add(self, name, data):
        path = safe_name(name)
        if path.suffix.lower() == ".kdtmap" and (
                not re.fullmatch(r"KDT-[0-9A-F]{10}\.kdtmap", path.name)
                or not data.startswith(b"KDTMAP01") or not 456 <= len(data) <= 16_000_000):
            raise ValueError("Недопустимая таблица восстановления.")
        if path.as_posix().casefold() in self.names or len(self.items) >= 5000:
            raise ValueError("Повтор имени или слишком много файлов.")
        self.total += len(data)
        if self.total > LIMIT + 10_000_000:
            raise ValueError("Слишком большой комплект.")
        self.names.add(path.as_posix().casefold())
        self.items[path] = data

    def unpack(self, payload, models=False):
        total = 0
        with zipfile.ZipFile(io.BytesIO(payload)) as archive:
            for entry in archive.infolist():
                path = safe_name(entry.filename)
                if stat.S_IFMT(entry.external_attr >> 16) not in (0, stat.S_IFREG):
                    raise ValueError("Запрещены ссылки и специальные файлы.")
                if models and path.suffix.lower() not in {".a3d", ".m3d", ".kdtmap"}:
                    raise ValueError("Неожиданный файл в комплекте моделей.")
                total += entry.file_size
                if total > (LIMIT if models else 10_000_000):
                    raise ValueError("Превышен размер распакованных файлов.")
                self.add(entry.filename, archive.read(entry))

    def receive(self, message, fetch):
        body = message_text(message)
        self.ticket = ticket_fields(body)
        receipts = RECEIPT.findall(body)
        if len(receipts) > 1 or "https://filebin.net/" in body and not receipts:
            raise ValueError("Требуется ручная проверка ссылки в отчёте.")
        if receipts:
            if not fetch:
                raise ValueError("Для получения архива нужен параметр --download.")
            bin_id, password, digest = receipts[0]
            self.unpack(unpack_envelope(download(bin_id), password, digest), models=True)
        for part in message.iter_attachments():
            name = part.get_filename() or ""
            if name == "KOMPAS-Report.zip":
                self.unpack(part.get_payload(decode=True))
            elif Path(name).suffix.lower() in SUFFIXES:
                self.add(name, part.get_payload(decode=True))
            else:
                raise ValueError("Письмо содержит вложение неизвестного типа.")

    def save(self, directory):
        if not self.items:
            print("Нет моделей или вложений.")
            return
        directory.mkdir(exist_ok=False)
        for path, data in self.items.items():
            target = directory.joinpath(*path.parts)
            target.parent.mkdir(exist_ok=True, parents=True)
            if not target.resolve().is_relative_to(directory.resolve()):
                raise ValueError("Файл вне рабочего каталога.")
            with target.open("xb") as output:
                output.write(data)
            print(hashlib.sha256(data).hexdigest(), len(data), path)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("message_id", type=lambda value: value.lower())
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--download", action="store_true")
    mode.add_argument("--plan", action="store_true", help="Check A/K/L and the local log before unpacking anything")
    args = parser.parse_args()
    if not re.fullmatch("[a-f0-9]{12,32}", args.message_id):
        parser.error("Ожидался идентификатор письма Gmail.")
    source = ROOT / (args.message_id + ".b64")
    if source.stat().st_size > 55_000_000:
        raise ValueError("Письмо превышает допустимый размер.")
    raw = base64.urlsafe_b64decode(source.read_bytes().strip() + b"===")
    message = email.message_from_bytes(raw, policy=email.policy.default)
    if not str(message["Subject"]).startswith(("Ошибка в KOMPAS Engineering Tools ", "Ошибка в KOMPAS Drawing Tools ")):
        raise ValueError("Неожиданная тема письма.")
    if args.plan:
        snapshot = ROOT / (args.message_id + ".rows.json")
        rows = json.loads(snapshot.read_text(encoding="utf-8-sig"))
        previous = json.loads((ROOT / "processed.json").read_text(encoding="utf-8-sig"))
        if not isinstance(rows, list) or not isinstance(previous, dict):
            raise ValueError("Неверный формат снимка журнала.")
        ticket = ticket_fields(message_text(message))
        print("PLAN", json.dumps(registration_plan(args.message_id, ticket, rows, previous)))
        return
    intake = Intake()
    intake.receive(message, args.download)
    if intake.ticket:
        print("KDT", json.dumps(intake.ticket))
    intake.save(ROOT / args.message_id)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, zipfile.BadZipFile, OSError, RuntimeError) as exc:
        # Network errors may include a private storage URL.
        sys.exit(f"Обработка остановлена. {type(exc).__name__}" +
                 (f" {exc}" if type(exc) is ValueError and "://" not in str(exc) else ""))
