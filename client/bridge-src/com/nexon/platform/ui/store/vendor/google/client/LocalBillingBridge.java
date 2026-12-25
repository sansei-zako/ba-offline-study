package com.nexon.platform.ui.store.vendor.google.client;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.lang.reflect.Constructor;
import java.lang.reflect.Field;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * Offline cash-shop bridge for the single-player Schale server.
 * It never contacts Google Play, Nexon, Yostar or any payment provider.
 * The only network peer is the player's own LAN server on port 5000.
 */
public final class LocalBillingBridge {
    private static final String BASE = "http://YOUR_LAN_HOST:5000";
    private static final String BRIDGE_HEADER = "X-Schale-Local-Billing";
    private static final String BRIDGE_TOKEN = "CHANGE_ME_LOCAL_BRIDGE_TOKEN_32_BYTES";
    private static final long ACCOUNT_UID = 2L;

    private LocalBillingBridge() {}

    private static final class HttpResult {
        final int code;
        final String body;
        HttpResult(int code, String body) { this.code = code; this.body = body; }
    }

    private static final class HttpHolder {
        HttpResult result;
        Throwable error;
    }

    private static HttpResult requestSync(String method, String path, String form) throws IOException {
        HttpURLConnection conn = null;
        try {
            URL url = new URL(BASE + path);
            conn = (HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(8000);
            conn.setUseCaches(false);
            conn.setInstanceFollowRedirects(false);
            conn.setRequestMethod(method);
            conn.setRequestProperty("X-Schale-Local-Billing", BRIDGE_TOKEN);
            conn.setRequestProperty("Accept", "text/plain");
            conn.setRequestProperty("Connection", "close");
            if (form != null) {
                byte[] bytes = form.getBytes(StandardCharsets.UTF_8);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/x-www-form-urlencoded; charset=UTF-8");
                conn.setFixedLengthStreamingMode(bytes.length);
                OutputStream os = conn.getOutputStream();
                try { os.write(bytes); os.flush(); } finally { os.close(); }
            }
            int code = conn.getResponseCode();
            InputStream in = code >= 400 ? conn.getErrorStream() : conn.getInputStream();
            String body = "";
            if (in != null) {
                try {
                    ByteArrayOutputStream out = new ByteArrayOutputStream();
                    byte[] buf = new byte[2048];
                    int n;
                    while ((n = in.read(buf)) != -1) out.write(buf, 0, n);
                    body = new String(out.toByteArray(), StandardCharsets.UTF_8);
                } finally { in.close(); }
            }
            return new HttpResult(code, body);
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    private static HttpResult request(String method, String path, String form) throws IOException {
        // Android forbids network I/O on its main thread. The game invokes billing
        // callbacks on the UI thread, so perform the short LAN request on a worker.
        final String[] args = new String[] { method, path, form };
        final HttpHolder holder = new HttpHolder();
        Thread worker = new Thread(new Runnable() {
            @Override public void run() {
                try { holder.result = requestSync(args[0], args[1], args[2]); }
                catch (Throwable t) { holder.error = t; }
            }
        }, "SchaleLocalBilling");
        worker.start();
        try { worker.join(12000L); }
        catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            throw new IOException("local billing interrupted");
        }
        if (worker.isAlive()) throw new IOException("local billing request timed out");
        if (holder.error != null) {
            if (holder.error instanceof IOException) throw (IOException) holder.error;
            throw new IOException("local billing transport failed: " + holder.error, holder.error);
        }
        return holder.result;
    }

    private static Map<String, String> fields(String body) {
        Map<String, String> map = new HashMap<String, String>();
        for (String raw : body.split("\\n")) {
            String line = raw.trim();
            int eq = line.indexOf('=');
            if (eq > 0) map.put(line.substring(0, eq), line.substring(eq + 1));
        }
        return map;
    }

    private static String json(String value) {
        if (value == null) return "";
        StringBuilder b = new StringBuilder();
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            switch (c) {
                case '\\': b.append("\\\\"); break;
                case '"': b.append("\\\""); break;
                case '\n': b.append("\\n"); break;
                case '\r': b.append("\\r"); break;
                case '\t': b.append("\\t"); break;
                default:
                    if (c < 0x20) b.append(String.format("\\u%04x", (int) c));
                    else b.append(c);
            }
        }
        return b.toString();
    }

    private static String amount(long minor) {
        long whole = minor / 100L;
        long frac = Math.abs(minor % 100L);
        return whole + "." + (frac < 10L ? "0" : "") + frac;
    }

    private static Object productDetails(String sku, long priceMinor) throws Exception {
        String title = "Blue Archive Local Pack";
        String formatted = "LOCAL " + amount(priceMinor);
        String value = "{"
            + "\"productId\":\"" + json(sku) + "\","
            + "\"type\":\"inapp\","
            + "\"title\":\"" + json(title) + "\","
            + "\"name\":\"" + json(title) + "\","
            + "\"description\":\"Local simulated cash-shop product. No real payment.\","
            + "\"packageDisplayName\":\"Blue Archive\","
            + "\"skuDetailsToken\":\"local-" + json(sku) + "\","
            + "\"oneTimePurchaseOfferDetails\":{"
            + "\"priceAmountMicros\":" + (priceMinor * 10000L) + ","
            + "\"priceCurrencyCode\":\"LOCAL\","
            + "\"formattedPrice\":\"" + json(formatted) + "\","
            + "\"offerTags\":[]"
            + "}"
            + "}";
        Class<?> cls = Class.forName("com.android.billingclient.api.d");
        Constructor<?> ctor = cls.getConstructor(String.class);
        return ctor.newInstance(value);
    }

    /** Called by the patched helper.queryProductDetails. */
    public static Object queryProductDetails(List<?> requestedIds) {
        List<Object> result = new ArrayList<Object>();
        try {
            Set<String> wanted = new HashSet<String>();
            List<String> matchedSkus = new ArrayList<String>();
            if (requestedIds != null) {
                for (Object id : requestedIds) if (id instanceof String) wanted.add((String) id);
            }
            HttpResult response = request("GET", "/api/local-billing/catalog", null);
            if (response.code != 200) throw new IOException("HTTP " + response.code + " " + response.body.trim());
            for (String raw : response.body.split("\\n")) {
                String line = raw.trim();
                if (line.length() == 0) continue;
                int bar = line.lastIndexOf('|');
                if (bar <= 0) continue;
                String sku = line.substring(0, bar);
                if (!wanted.contains(sku)) continue;
                long priceMinor = Long.parseLong(line.substring(bar + 1));
                if (priceMinor <= 0) continue;
                result.add(productDetails(sku, priceMinor));
                matchedSkus.add(sku);
            }
            System.err.println("LocalBillingBridge: offline catalog matched " + result.size() + "/" + wanted.size() + " requested product(s) wanted=" + wanted + " matched=" + matchedSkus);
        } catch (Throwable t) {
            System.err.println("LocalBillingBridge: catalog unavailable: " + t);
            t.printStackTrace();
        }
        return result;
    }

    /** Called by the patched helper.initiatePurchaseFlow; returns GoogleStorePurchaseResult.Success. */
    public static Object purchase(Object activity, Object productDetails, String encryptedUserId, String developerPayload) throws Exception {
        String sku = "<unread>";
        try {
            System.err.println("LocalBillingBridge: purchase entry activity=" + activity + " details=" + productDetails + " encryptedUserId=" + encryptedUserId + " payload=" + developerPayload);
            Field productIdField = productDetails.getClass().getField("c");
            sku = (String) productIdField.get(productDetails);
            String form = "productId=" + URLEncoder.encode(sku, "UTF-8") + "&quantity=1&accountUid=" + ACCOUNT_UID;
            System.err.println("LocalBillingBridge: request local authorization for " + sku + ", no Google Play call");
            HttpResult response = request("POST", "/api/local-billing/purchase", form);
            System.err.println("LocalBillingBridge: local purchase HTTP " + response.code + " body=" + response.body.trim());
            if (response.code != 200) throw new IOException("local purchase rejected: HTTP " + response.code + " " + response.body.trim());
            Map<String, String> f = fields(response.body);
            String orderId = f.get("orderId");
            String token = f.get("token");
            if (!"authorized".equals(f.get("status")) || orderId == null || token == null) {
                throw new IOException("local purchase returned an incomplete authorization: " + response.body.trim());
            }
            long now = System.currentTimeMillis();
            String purchaseJson = "{"
                + "\"orderId\":\"" + json(orderId) + "\","
                + "\"packageName\":\"com.nexon.bluearchive\","
                + "\"productId\":\"" + json(sku) + "\","
                + "\"productIds\":[\"" + json(sku) + "\"],"
                + "\"purchaseTime\":" + now + ","
                + "\"purchaseState\":1,"
                + "\"purchaseToken\":\"" + json(token) + "\","
                + "\"quantity\":1,"
                + "\"acknowledged\":true,"
                + "\"autoRenewing\":false,"
                + "\"developerPayload\":\"\""
                + "}";
            Class<?> purchaseClass = Class.forName("com.android.billingclient.api.Purchase");
            Object purchase = purchaseClass.getConstructor(String.class, String.class)
                .newInstance(purchaseJson, "local-simulated-receipt-no-real-payment");
            Class<?> successClass = Class.forName("com.nexon.platform.ui.store.vendor.google.client.GoogleStorePurchaseResult$Success");
            System.err.println("LocalBillingBridge: local authorization " + orderId + " for " + sku + " (" + f.get("amount") + " " + f.get("currency") + "), no Google Play call");
            return successClass.getConstructor(purchaseClass).newInstance(purchase);
        } catch (Exception e) {
            System.err.println("LocalBillingBridge: purchase failed for " + sku + ": " + e);
            e.printStackTrace();
            throw e;
        } catch (Error e) {
            System.err.println("LocalBillingBridge: purchase error for " + sku + ": " + e);
            e.printStackTrace();
            throw e;
        }
    }

    public static boolean isReady() { return true; }
    public static int getConnectionState() { return 2; }
    public static String getCountryCode() { return "US"; }
    public static void destroy() { }

    private static Object successUnit() throws Exception {
        return Class.forName("Y7.C").getField("a").get(null);
    }

    public static Object acknowledgePurchase(String token) throws Exception {
        System.err.println("LocalBillingBridge: acknowledge kept local, no Google Play call");
        return successUnit();
    }

    public static Object consume(String token) throws Exception {
        System.err.println("LocalBillingBridge: consume kept local, no Google Play call");
        // NUIGoogleStoreVendorManager.consumePurchase casts the helper result to String.
        // Return the local receipt token; no Play consume request is made.
        return token == null ? "local-consumed" : token;
    }

    /**
     * Called at the start of NUIBillingDeliveryTracker.fetch. Only our explicit
     * offline stamp is handled here; all real stamps still use the original SDK.
     * The status is read from the player's Schale server and converted to the
     * SDK's response type, so the stock delivery state machine can finish.
     */
    public static Object queryLocalStampStatus(String stampId) throws Exception {
        if (!"local-offline-stamp".equals(stampId)) return null;
        String path = "/api/local-billing/stamp/status?stampId=" + URLEncoder.encode(stampId, "UTF-8");
        HttpResult response = request("GET", path, null);
        System.err.println("LocalBillingBridge: local stamp status HTTP " + response.code + " body=" + response.body.trim());
        if (response.code != 200) throw new IOException("local stamp status rejected: HTTP " + response.code + " " + response.body.trim());
        Map<String, String> f = fields(response.body);
        if (!"finished".equals(f.get("status")) || !"50".equals(f.get("txStatus")) || !stampId.equals(f.get("stampId"))) {
            throw new IOException("local stamp status returned an unexpected response: " + response.body.trim());
        }
        Class<?> responseClass = Class.forName("com.nexon.core_ktx.core.networking.rpcs.stamp.response.NXPStampStatusResponse");
        Object stampResponse = responseClass.getConstructor(String.class, int.class).newInstance(stampId, Integer.valueOf(50));
        System.err.println("LocalBillingBridge: local stamp finished orderId=" + f.get("orderId") + ", no Nexon/Google payment call");
        return stampResponse;
    }

    public static Object startServiceConnection(Object context) throws Exception {
        System.err.println("LocalBillingBridge: startServiceConnection virtual, no Google Play call");
        return successUnit();
    }

    public static Object updateBillingConfig() throws Exception {
        return successUnit();
    }

    public static Object queryPurchasesLegacy(String type, boolean enabled) {
        return new ArrayList<Object>();
    }

    public static Object queryPurchasesIoaf() {
        return new ArrayList<Object>();
    }

    // Diagnostic-only helpers used by the temporary state-machine probe.
    public static void tracePoint(String point, Object value) {
        System.err.println("LocalBillingBridge: PROBE " + point + " -> " + value);
    }

    public static void traceThrowable(Throwable error) {
        System.err.println("LocalBillingBridge: ORDER THROWABLE " + error);
        if (error != null) {
            error.printStackTrace(System.err);
        }
        Throwable cause = error == null ? null : error.getCause();
        int depth = 0;
        while (cause != null && depth++ < 4) {
            System.err.println("LocalBillingBridge: CAUSE " + cause);
            cause.printStackTrace(System.err);
            cause = cause.getCause();
        }
    }

    public static void traceState(Object state, Object handler) {
        try {
            Class<?> sc = state.getClass();
            String name = String.valueOf(sc.getMethod("getStateName").invoke(state));
            Object status = sc.getMethod("getStatus").invoke(state);
            Object h = handler.getClass().getMethod("getTransaction").invoke(handler);
            Object tx = h.getClass().getMethod("get").invoke(h);
            Object err = null;
            try {
                err = h.getClass().getMethod("getError$nexon_platform_ui_release").invoke(h);
            } catch (Throwable ignored) {
                try {
                    err = h.getClass().getMethod("getError").invoke(h);
                } catch (Throwable ignored2) { }
            }
            System.err.println("LocalBillingBridge: STATE " + name + " status=" + status + " error=" + err + " tx=" + tx);
        } catch (Throwable t) {
            System.err.println("LocalBillingBridge: STATE trace failed " + t);
        }
    }
}
