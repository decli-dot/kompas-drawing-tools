import io
import unittest
import zipfile
from email.message import EmailMessage

from Tools.support_inbox import Intake, RECEIPT, safe_name, unpack_envelope, ticket_fields, registration_plan


def archive(files):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as bundle:
        for name, body in files:
            bundle.writestr(name, body)
    return buffer.getvalue()


class SupportInboxChecks(unittest.TestCase):
    def test_private_kit(self):
        key = "Assembly/KDT-123456ABCD.kdtmap"
        data = b"KDTMAP01" + bytes(448)
        kit = archive([(key, data), ("Assembly/A-123456ABCD-0001.a3d", b"assembly")])
        received = Intake()
        received.unpack(kit, models=True)
        self.assertEqual(received.items[safe_name(key)], data)
        for bad, value in [(key, b"clear text"), ("private.kdtkey", data), ("x.kdtmap", data),
                           ("../outside.kdtmap", data), ("Assembly/Note.txt", data)]:
            with self.assertRaises(ValueError):
                Intake().unpack(archive([(bad, value)]), models=True)

    def test_registration(self):
        ticket = {"hash": "a" * 64, "event": "1" * 32}
        rows = [["KDT-0007", "", "old"], ["KDT-0003", "", ""], ["", "", ""]]
        log = {"old": {"ticket": "KDT-0009"}}
        plan = lambda: registration_plan("new", ticket, rows, log)
        self.assertEqual(plan(), {"action": "register", "number": "KDT-0010"})
        rows.append(["KDT-0010", ticket["hash"], ticket["event"]])
        self.assertEqual(plan(), {"action": "repeat", "number": "KDT-0010"})
        ticket["event"] = "2" * 32
        self.assertEqual(plan(), {"action": "supplement", "number": "KDT-0010"})
        log["earlier"] = {"ticket": "KDT-0010", "event": ticket["event"]}
        self.assertEqual(plan()["action"], "repeat")
        rows.append(["KDT-0011", ticket["hash"], "other"])
        with self.assertRaises(ValueError):
            plan()
        rows.pop()
        ticket["hash"] = "b" * 64
        with self.assertRaises(ValueError):
            plan()
        self.assertEqual(registration_plan("old", None, rows, {})["action"], "repeat")
        with self.assertRaises(ValueError):
            registration_plan("new", None, [["KDT-0004", "", ""], ["KDT-0004", "", ""]], {})

    def test_ticket(self):
        digest, event = "a" * 64, "12" * 16
        receipt = f"KDT-KEY: {digest}\r\nKDT-MSG: {event}\r\n"
        self.assertIsNone(ticket_fields("Старый отчёт без идентификатора"))
        for body, kind in [(receipt, "plain"), (receipt.replace("\r\n", "<br>"), "html")]:
            letter = EmailMessage()
            letter.set_content("Состав изделия\n" + body + "Тема · Размер листа", subtype=kind)
            intake = Intake()
            intake.receive(letter, False)
            self.assertEqual(intake.ticket, {"hash": digest, "event": event})
        for bad in (receipt * 2, receipt.replace(event, "invalid"), receipt.replace(digest, "0"), "KDT-MSG: " + event):
            with self.assertRaises(ValueError):
                ticket_fields(bad)

    def test_report_and_models(self):
        letter = EmailMessage()
        letter.set_content("Прошу проверить модель.")
        letter.add_attachment(archive([("KOMPAS-Analysis.txt", b"analysis"),
                                       ("Узел/Фланец.m3d", b"model")]),
                              maintype="application", subtype="zip", filename="KOMPAS-Report.zip")
        intake = Intake()
        intake.receive(letter, False)
        self.assertEqual(intake.items[safe_name("Узел/Фланец.m3d")], b"model")
        self.assertEqual(intake.items[safe_name("KOMPAS-Analysis.txt")], b"analysis")

    def test_reject_unsafe_names_and_links(self):
        for name in ("../x.m3d", "sub\\..\\x.m3d", "c:/part.a3d", "x.exe", "nul.txt",
                     "//server/t.m3d", ".\\x.txt", "f:stream.txt", "x/\u202efile.m3d"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                safe_name(name)
        link = zipfile.ZipInfo("model.m3d")
        link.external_attr = 0o120777 << 16
        with self.assertRaises(ValueError):
            Intake().unpack(archive([(link, b"file")]))
        with self.assertRaises(ValueError):
            Intake().unpack(archive([("A.m3d", b"a"), ("a.m3d", b"b")]))

    def test_only_expected_transfer(self):
        receipt = ("https://filebin.net/" + "a"*32 + "\nПароль ZIP (AES-256)  " + "b"*32 +
                   "\nОткройте архив в 7-Zip и распакуйте вложенный Assembly.zip.\nSHA-256  " + "c"*64)
        self.assertTrue(RECEIPT.fullmatch(receipt))
        self.assertFalse(RECEIPT.fullmatch(receipt.replace("filebin.net", "filebin.net.invalid")))
        with self.assertRaises(ValueError):
            unpack_envelope(b"modified", "b"*32, "c"*64)
        with self.assertRaises(ValueError):
            Intake().unpack(archive([("unexpected.txt", b"txt")]), models=True)
        letter = EmailMessage()
        letter.set_content(receipt)
        with self.assertRaises(ValueError):
            Intake().receive(letter, False)


if __name__ == "__main__":
    unittest.main()
