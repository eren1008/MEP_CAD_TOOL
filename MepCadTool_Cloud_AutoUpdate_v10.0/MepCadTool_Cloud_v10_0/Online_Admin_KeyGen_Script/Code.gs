/**
 * =========================================================================
 * MEP CAD Tool — Online Admin KeyGen + Request Inbox (Google Apps Script)
 * Prepared for Eng. Ahmed Reda — Version 8.3
 * =========================================================================
 * هذا الملف يعمل بالكامل على سيرفرات Google (المفتاح الخاص لا يخرج للمتصفح أبداً).
 * يجمع بين:
 *   1) استقبال طلبات التفعيل من داخل أوتوكاد (doPost) وإرسال بريد لك برابط مباشر للوحة التفعيل.
 *   2) لوحة تحكم ويب (AdminPanel.html) تفتحها من جوالك أو أي متصفح برقم سري (ADMIN_PIN)،
 *      تختار الطلب والباقة (أسبوع تجربة / شهر / 3 شهور / سنة / دائم) وتضغط زر واحد فيولّد
 *      المفتاح (MEPSN2-) ويرسله تلقائياً على إيميل العميل!
 */

// 1) بريدك الإلكتروني لاستقبال إشعارات الطلبات
var OWNER_EMAIL = "ahmed6389034@gmail.com";

// 2) الرقم السري للدخول إلى لوحة توليد المفاتيح أونلاين (غيّره لأي رقم/كلمة سر تريدها)
var ADMIN_PIN = "1956";

// 3) المفتاح الخاص RSA-2048 (سرّي — يبقى على سيرفر Google فقط ولا يظهر أبداً للعملاء)
var PRIVATE_KEY_PEM =
  "-----BEGIN PRIVATE KEY-----\n" +
  "MIIEvgIBADANBgkqhkiG9w0BAQEFAASCBKgwggSkAgEAAoIBAQDQKb/xIDF9k7GH\n" +
  "d7d5L0Nl3a858fTE7V7DkRw3fjkAY33oZYRav1P7oyQahQTqk75g/Qw4tY9ABEBj\n" +
  "OsW2OTyaFe+1e1tMcP2LcwOsJij8Wt8UQQetiLhCas2HgBlvq17olKdqnbpXqBIr\n" +
  "i3C5VaZBzWCJt5WeUd/1TSdN3Tj+8nIS6TPCYu4wRa/LveGSuEZCeUv7yx4xz+S9\n" +
  "WufCcsmibI1KDZypzHGQ5p7Cb8BzZ/qfxtSimBbiAgil7cBmKz9a8QKnFEJ5pW9x\n" +
  "XLos3NT3Vdtp0aZmiZbMgYr6vskqCHHS1TuOOC4s3VklMFee9YErg5+zx5gwvrKh\n" +
  "PDeEZgL1AgMBAAECggEARyhub7vkjxvkzP00n91zOag9VR6L4KGQCmRZc/LXA3X/\n" +
  "PWkuhGLxD40mM1aTZqjYpIj8G4qdDHInnIQjv/Xy7G1hQvWHMStS0M+hSsDEs/dQ\n" +
  "WLkeKckZy8J8vbwhddXsHK9sR3rhj0Np6q7A+un3ankNbiZuo+8zEsSsEeb0q9mQ\n" +
  "g1eHiJ4AoNzqUJk/MYGUfGGhLpN20n51ubrR1U9FXSKQvvabKvjWyseU93M542rz\n" +
  "g6kJiU1PKlxrFsYIxl21ScC9afgiYVE55jHqZZVUqx5avP8qzvpO6F6GnwjmfeOC\n" +
  "z+SxWakVsaRUcg8TfXVLs1Uf4w53bw5yOQSxETUJJQKBgQD8ovQADuigwScLWsK9\n" +
  "Dd1lpNmAjkLRvIR6w1k/WHbby8ZwuTW4RZMphLjtLkH4XHEAdWgUCmcVZdSvitpE\n" +
  "2RTA/0V6lO7Eqs7786n6Nz2MCZc7nPALN+y9fkwgUHmBo4iDHCaKKrcZdgUPTDwG\n" +
  "Cde2Rn1L59uoJLcbh/sCvcaTEwKBgQDS7zhk9h03CeGesvc8qsivho07DmgGLq8F\n" +
  "XumWCa/ueUeCK0Orpk5mu8j0rZQ1sMZJkKWzWMARJ8JIcWUCH3CcdovO4ziDcqBA\n" +
  "DZbz2A1Y5gf28F0CTzlgtUxocR43O5tcXOT1CGFJbig+ErwmBDlUdSUBpT+cv9L3\n" +
  "LAHpKg9K1wKBgQCdfZwsWR7t79s+OdNCdd052x14Bbdj9miD+zmswqI9/Pd1GBCE\n" +
  "EmNeM43w1bBsenw7c/Vw4NdIQJXo5N+Sod1NPxV6CFQcp/qmmEyzXjJxFR2BHSGL\n" +
  "bM6Zhp1AW8qTZXXZffgMk/pW1frrgXO9s+8Ugzbi1eRaGqFHeWqiV9ntnwKBgGaH\n" +
  "wXHR8AGA3Bq4A1WJ7mLjlGLQbeATcR+7Mu+rZckVSp0LSql0/UcSoGvOs+wlMT0x\n" +
  "AlpbGYE9QkLUW7Tcc3Cabvrxl9bNMPfxox6ENniv189ApvUobUuE1M8vrPBMGQic\n" +
  "Xu58VE3NLeJ+WNZh1zwmdQaHvJQE6hcbXRJpT2WhAoGBAOOpPwT70p+b6q73+EW/\n" +
  "gKjVpGjzLETUnL0SbZQyeRoN4HE74VPE4HqxPHZjwlwNv/vXET9udOTkba8lzVb1\n" +
  "lb0okS5HE+Q9EbciVTqMlLYj4ZKAsj9lB1BuJ7kAToY2P81hQiSzK01Wu2PlzOI/\n" +
  "CDmWHtv26shY6v1l1KjbPnh7\n" +
  "-----END PRIVATE KEY-----\n";

var REQUESTS_KEY = "MEP_REQUESTS_LIST_V83";

// =========================================================================
// دالة اختبار: شغّلها مرة واحدة من زر Run للتأكد من الإيميل والتوقيع الرقمي
// =========================================================================
function testOnlineKeyGenAndEmail() {
  var testKey = signLicenseKey("TRIAL", "MEP-770E-7E58-0872-22E5", 7);
  Logger.log("Generated Test Key OK: " + testKey.keySn.substring(0, 45) + "...");

  var to = getRecipientEmail("");
  MailApp.sendEmail({
    to: to,
    subject: "✅ اختبار لوحة KeyGen أونلاين (MEP CAD Tool v8.3)",
    body: "تم اختبار التوقيع الرقمي وإرسال البريد بنجاح!\n\nرابط لوحة التحكم: " + getWebAppUrl()
  });
  Logger.log("Test email sent to: " + to);
}

function getWebAppUrl() {
  try {
    return ScriptApp.getService().getUrl() || "";
  } catch (e) {
    return "";
  }
}

function getRecipientEmail(fallback) {
  if (OWNER_EMAIL && OWNER_EMAIL.indexOf("@") > 0) return OWNER_EMAIL.trim();
  var eff = Session.getEffectiveUser().getEmail();
  if (eff && eff.indexOf("@") > 0) return eff.trim();
  if (fallback && fallback.indexOf("@") > 0) return fallback.trim();
  throw new Error("OWNER_EMAIL is not configured.");
}

// =========================================================================
// 1. فتح لوحة التحكم أونلاين من أي متصفح أو جوال (doGet)
// =========================================================================
function doGet(e) {
  var params = (e && e.parameter) ? e.parameter : {};
  if (params.mode === "ping") {
    return ContentService
      .createTextOutput("MEP CAD Tool Cloud KeyGen & Email Bridge v8.3 is LIVE!")
      .setMimeType(ContentService.MimeType.TEXT);
  }

  var tmpl = HtmlService.createTemplateFromFile("AdminPanel");
  tmpl.prefillMid = (params.mid || "").toString().trim().toUpperCase();
  tmpl.prefillEmail = (params.email || "").toString().trim().toLowerCase();
  tmpl.prefillType = (params.type || "").toString().trim().toUpperCase();
  tmpl.prefillReqId = (params.reqId || "").toString().trim();

  return tmpl.evaluate()
    .setTitle("MEP CAD Tool — Online KeyGen Admin")
    .setXFrameOptionsMode(HtmlService.XFrameOptionsMode.ALLOWALL)
    .addMetaTag("viewport", "width=device-width, initial-scale=1");
}

// =========================================================================
// 2. استقبال طلبات التفعيل من داخل أوتوكاد (doPost)
// =========================================================================
function doPost(e) {
  try {
    var raw = (e && e.postData && e.postData.contents) ? e.postData.contents : "{}";
    var data = JSON.parse(raw);

    var to = getRecipientEmail(data.ownerEmail || "");
    var reqEmail = (data.email || "Not provided").toString().trim().toLowerCase();
    var mid = (data.machineId || "Unknown").toString().trim().toUpperCase();
    var reqType = (data.requestType || "FREE 7-DAY TRIAL").toString().trim();
    var pcName = (data.pcName || "Unknown PC").toString().trim();
    var reqDate = (data.requestDateUtc || Utilities.formatDate(new Date(), "UTC", "yyyy-MM-dd HH:mm") + " UTC").toString();

    var props = PropertiesService.getScriptProperties();
    var devKey = "DEV_" + mid;
    var prevDev = props.getProperty(devKey);
    var isDuplicate = Boolean(prevDev);

    // حفظ الطلب في قائمة الطلبات الواردة باللوحة الأونلاين
    var reqId = "REQ-" + new Date().getTime().toString(36).toUpperCase();
    var list = loadRequestsList();
    list.unshift({
      id: reqId,
      email: reqEmail,
      machineId: mid,
      pcName: pcName,
      requestType: reqType,
      dateUtc: reqDate,
      isDuplicate: isDuplicate,
      status: "PENDING",
      issuedTier: "",
      issuedDays: 0,
      issuedExpiry: ""
    });
    if (list.length > 60) list = list.slice(0, 60);
    saveRequestsList(list);

    if (!isDuplicate && mid.indexOf("MEP-") === 0) {
      props.setProperty(devKey, reqEmail + " | " + reqDate);
    }

    // رابط مباشر يفتح لوحة KeyGen أونلاين بالبيانات جاهزة
    var baseUrl = getWebAppUrl();
    var isProReq = reqType.toUpperCase().indexOf("PRO") >= 0;
    var adminLink = baseUrl
      ? (baseUrl + "?mid=" + encodeURIComponent(mid) + "&email=" + encodeURIComponent(reqEmail) + "&type=" + (isProReq ? "PRO" : "TRIAL") + "&reqId=" + encodeURIComponent(reqId))
      : "";

    var dupHtml = isDuplicate
      ? "<div style='background:#fdecea;color:#b71c1c;padding:10px;border-radius:6px;font-weight:bold;margin:10px 0;'>🔴 تحذير: جهاز مكرر! سبق له طلب كود من قبل (" + escapeHtml(prevDev) + ") — أصدر له كود PRO مدفوع فقط.</div>"
      : "<div style='background:#e8f5e9;color:#1b5e20;padding:10px;border-radius:6px;font-weight:bold;margin:10px 0;'>🟢 جهاز جديد (أول طلب على هذا الكمبيوتر)</div>";

    var btnHtml = adminLink
      ? ("<p style='margin-top:16px;text-align:center;'>" +
         "<a href='" + adminLink + "' style='display:inline-block;background:#1a73e8;color:#ffffff;text-decoration:none;padding:12px 24px;border-radius:8px;font-weight:bold;font-size:15px;'>" +
         "🔑 فتح لوحة توليد المفتاح وإرساله للعميل فوراً</a></p>")
      : "";

    var htmlBody =
      "<div style='font-family:Segoe UI,Tahoma,Arial,sans-serif;max-width:600px;color:#222;'>" +
      "<h2 style='color:#1a73e8;margin-bottom:8px;'>طلب كود تفعيل — MEP CAD Tool</h2>" +
      "<div style='background:#f6f8fa;border:1px solid #d0d7de;border-radius:8px;padding:14px;'>" +
      "<p style='margin:6px 0;'><b>نوع الطلب:</b> " + escapeHtml(reqType) + "</p>" +
      "<p style='margin:6px 0;'><b>إيميل العميل:</b> " + escapeHtml(reqEmail) + "</p>" +
      "<p style='margin:6px 0;'><b>Machine ID:</b> <span style='font-family:Consolas,monospace;background:#fff3cd;padding:3px 8px;border-radius:4px;font-weight:bold;font-size:15px;'>" + escapeHtml(mid) + "</span></p>" +
      "<p style='margin:6px 0;'><b>اسم الجهاز:</b> " + escapeHtml(pcName) + "</p>" +
      "<p style='margin:6px 0;'><b>التاريخ:</b> " + escapeHtml(reqDate) + "</p>" +
      dupHtml +
      "</div>" +
      btnHtml +
      "</div>";

    var plainBody =
      "طلب كود تفعيل جديد (MEP CAD Tool):\n" +
      "Type: " + reqType + "\nEmail: " + reqEmail + "\nMachine ID: " + mid + "\n" +
      (adminLink ? ("\nافتح لوحة KeyGen أونلاين لإصدار وإرسال الكود:\n" + adminLink) : "");

    var mailOpt = {
      to: to,
      subject: (isDuplicate ? "⚠️ [مكرر] " : "🔔 ") + "طلب كود MEP CAD Tool — " + reqEmail,
      body: plainBody,
      htmlBody: htmlBody
    };
    if (reqEmail.indexOf("@") > 0) mailOpt.replyTo = reqEmail;
    MailApp.sendEmail(mailOpt);

    return ContentService
      .createTextOutput(JSON.stringify({ ok: true, sentTo: to, reqId: reqId, duplicate: isDuplicate }))
      .setMimeType(ContentService.MimeType.JSON);
  } catch (err) {
    return ContentService
      .createTextOutput(JSON.stringify({ ok: false, error: err.toString() }))
      .setMimeType(ContentService.MimeType.JSON);
  }
}

// =========================================================================
// 3. دوال لوحة التحكم الأونلاين (تُستدعى من AdminPanel.html عبر google.script.run)
// =========================================================================
function adminLoginAndFetch(pin) {
  if (String(pin || "").trim() !== String(ADMIN_PIN).trim()) {
    return { ok: false, error: "الرقم السري غير صحيح (Wrong Admin PIN)." };
  }
  return {
    ok: true,
    requests: loadRequestsList(),
    ownerEmail: getRecipientEmail("")
  };
}

function adminGenerateAndSendKey(pin, machineId, userEmail, tier, days, sendEmailToUser, requestId) {
  if (String(pin || "").trim() !== String(ADMIN_PIN).trim()) {
    return { ok: false, error: "غير مصرح — الرقم السري غير صحيح." };
  }

  var mid = String(machineId || "").trim().toUpperCase();
  if (mid.indexOf("MEP-") !== 0 || mid.length < 12) {
    return { ok: false, error: "يرجى إدخال Machine ID صحيح يبدأ بـ MEP-" };
  }

  var normTier = (String(tier || "TRIAL").toUpperCase() === "PRO") ? "PRO" : "TRIAL";
  var validDays = parseInt(days, 10);
  if (isNaN(validDays) || validDays < 1) validDays = (normTier === "PRO") ? 30 : 7;

  var signed = signLicenseKey(normTier, mid, validDays);

  // إرسال الإيميل تلقائياً للعميل بالكود وتعليمات التفعيل
  var emailed = false;
  var emailError = "";
  var cleanEmail = String(userEmail || "").trim().toLowerCase();

  var arPlan = (normTier === "PRO")
    ? ("اشتراك مدفوع (PRO) لمدة " + validDays + " يوم")
    : ("تجربة مجانية لمدة " + validDays + " يوم (مرة واحدة للجهاز)");

  var replyText =
    "مرحباً،\n" +
    "تمت الموافقة على إصدار مفتاح التفعيل الخاص ببرنامج MEP CAD Tool (" + arPlan + ") لجهازك فقط (" + mid + ") وحتى تاريخ " + signed.expiryStr + ":\n\n" +
    signed.keySn + "\n\n" +
    "طريقة التفعيل:\n" +
    "1) افتح أوتوكاد واضغط على أي تبويب من تبويبات الأداة.\n" +
    "2) في تبويب (1. Activate KEY SN) الصق المفتاح أعلاه بالكامل واضغط Activate.\n\n" +
    "— م. أحمد رضا | Senior Mechanical Engineer (+966567161956)";

  if (sendEmailToUser && cleanEmail.indexOf("@") > 0) {
    try {
      var custHtml =
        "<div style='font-family:Segoe UI,Tahoma,Arial,sans-serif;direction:rtl;text-align:right;max-width:620px;color:#222;'>" +
        "<h2 style='color:#0f766e;'>مفتاح تفعيل برنامج MEP CAD Tool</h2>" +
        "<p>مرحباً، تمت الموافقة على إصدار مفتاح التفعيل الخاص بك:</p>" +
        "<div style='background:#f0fdf4;border:1px solid #86efac;border-radius:8px;padding:14px;margin:12px 0;'>" +
        "<p style='margin:4px 0;'><b>نوع الباقة:</b> " + escapeHtml(arPlan) + "</p>" +
        "<p style='margin:4px 0;'><b>بصمة الجهاز (Machine ID):</b> <span style='font-family:Consolas,monospace;'>" + escapeHtml(mid) + "</span></p>" +
        "<p style='margin:4px 0;'><b>صالح حتى تاريخ:</b> " + escapeHtml(signed.expiryStr) + "</p>" +
        "</div>" +
        "<p style='font-weight:bold;margin-bottom:6px;'>كود التفعيل (KEY SN) — انسخه بالكامل:</p>" +
        "<div style='direction:ltr;text-align:left;font-family:Consolas,monospace;font-size:12px;background:#1e293b;color:#86efac;padding:12px;border-radius:6px;word-break:break-all;'>" +
        escapeHtml(signed.keySn) +
        "</div>" +
        "<p style='margin-top:14px;color:#444;'><b>طريقة التفعيل داخل أوتوكاد:</b><br>" +
        "1. افتح أوتوكاد واضغط على أي تبويب للأداة (أو زر Account &amp; License).<br>" +
        "2. الصق الكود أعلاه في خانة <b>Activate KEY SN</b> واضغط <b>Activate</b>.</p>" +
        "<p style='color:#666;font-size:12px;margin-top:14px;'>مع تحيات: م. أحمد رضا — +966567161956</p>" +
        "</div>";

      MailApp.sendEmail({
        to: cleanEmail,
        subject: "🔑 مفتاح التفعيل (KEY SN) — MEP CAD Tool (" + normTier + " — " + validDays + " Days)",
        body: replyText,
        htmlBody: custHtml
      });
      emailed = true;
    } catch (ex) {
      emailError = ex.toString();
    }
  }

  // تحديث سجل الطلبات وحفظ الجهاز
  var props = PropertiesService.getScriptProperties();
  props.setProperty("DEV_" + mid, (cleanEmail || "direct") + " | " + normTier + " (" + validDays + "d) | " + signed.issuedStr);

  var list = loadRequestsList();
  var found = false;
  for (var i = 0; i < list.length; i++) {
    if ((requestId && list[i].id === requestId) || (!requestId && list[i].machineId === mid && list[i].status === "PENDING")) {
      list[i].status = "APPROVED";
      list[i].issuedTier = normTier;
      list[i].issuedDays = validDays;
      list[i].issuedExpiry = signed.expiryStr;
      found = true;
      break;
    }
  }
  if (!found) {
    list.unshift({
      id: "MAN-" + new Date().getTime().toString(36).toUpperCase(),
      email: cleanEmail || "—",
      machineId: mid,
      pcName: "Manual Issue",
      requestType: normTier + " (" + validDays + "d)",
      dateUtc: signed.issuedStr,
      isDuplicate: false,
      status: "APPROVED",
      issuedTier: normTier,
      issuedDays: validDays,
      issuedExpiry: signed.expiryStr
    });
    if (list.length > 60) list = list.slice(0, 60);
  }
  saveRequestsList(list);

  return {
    ok: true,
    keySn: signed.keySn,
    keyId: signed.keyId,
    tier: normTier,
    days: validDays,
    expiryDate: signed.expiryStr,
    emailed: emailed,
    emailError: emailError,
    replyText: replyText,
    requests: list
  };
}

function adminDeleteRequest(pin, requestId) {
  if (String(pin || "").trim() !== String(ADMIN_PIN).trim()) {
    return { ok: false, error: "Wrong PIN" };
  }
  var list = loadRequestsList().filter(function(r) { return r.id !== requestId; });
  saveRequestsList(list);
  return { ok: true, requests: list };
}

// =========================================================================
// 4. محرك التوقيع الرقمي RSA-2048 (متطابق 100% مع C# LicenseCryptoStore)
// =========================================================================
function signLicenseKey(tierCode, machineId, validDays) {
  var nowUtc = new Date();
  var issuedDate = new Date(Date.UTC(nowUtc.getUTCFullYear(), nowUtc.getUTCMonth(), nowUtc.getUTCDate()));
  var expiryDate = new Date(issuedDate.getTime() + (validDays * 86400000));

  var issuedCompact = Utilities.formatDate(issuedDate, "UTC", "yyyyMMdd");
  var expiryCompact = Utilities.formatDate(expiryDate, "UTC", "yyyyMMdd");
  var issuedStr = Utilities.formatDate(issuedDate, "UTC", "yyyy-MM-dd");
  var expiryStr = Utilities.formatDate(expiryDate, "UTC", "yyyy-MM-dd");

  var randHex = Utilities.getUuid().replace(/-/g, "").substring(0, 6).toUpperCase();
  var keyId = tierCode + "-" + issuedCompact + "-" + randHex;

  // نفس صيغة V2 بالضبط: V2|TRIAL or PRO|MACHINE_ID|ISSUE|EXPIRY|DAYS|KEY_ID
  var payload = "V2|" + tierCode + "|" + machineId + "|" + issuedCompact + "|" + expiryCompact + "|" + validDays + "|" + keyId;

  var payloadBytes = Utilities.newBlob(payload).getBytes();
  var sigBytes = Utilities.computeRsaSha256Signature(payload, PRIVATE_KEY_PEM);

  var b64Payload = Utilities.base64EncodeWebSafe(payloadBytes).replace(/=+$/, "");
  var b64Sig = Utilities.base64EncodeWebSafe(sigBytes).replace(/=+$/, "");
  var keySn = "MEPSN2-" + b64Payload + "." + b64Sig;

  return {
    keySn: keySn,
    keyId: keyId,
    issuedStr: issuedStr,
    expiryStr: expiryStr
  };
}

function loadRequestsList() {
  try {
    var raw = PropertiesService.getScriptProperties().getProperty(REQUESTS_KEY);
    return raw ? JSON.parse(raw) : [];
  } catch (e) {
    return [];
  }
}

function saveRequestsList(list) {
  PropertiesService.getScriptProperties().setProperty(REQUESTS_KEY, JSON.stringify(list));
}

function escapeHtml(text) {
  return (text || "").toString()
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}
