package net.kdt.pojavlaunch;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.UUID;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/**
 * Minimal Android-side HVMC device authorization and lease API adapter.
 *
 * All methods perform network I/O synchronously: call them from a worker
 * thread, never the Android main thread. Lease credentials are intentionally
 * kept only in the returned in-memory Lease object; do not serialize it.
 */
public final class AccountPoolClient {
    public static final class ApiException extends IllegalStateException {
        public final int statusCode;
        public final boolean blocked;
        ApiException(int statusCode, String message, boolean blocked) {
            super(message);
            this.statusCode = statusCode;
            this.blocked = blocked;
        }
    }
    private static final String API = "https://accounts.hvmc.nl";
    private static final String PREFS = "hvmc_device";
    private static final String CLIENT_ID = "client_id";
    private static final String DEVICE_TOKEN = "device_token";
    private static final String KEY_ALIAS = "hvmc_device_token_v1";
    private static final int TIMEOUT_MS = 15000;

    private final Context app;
    private final SharedPreferences prefs;

    public static final class Lease {
        public final String leaseId, username, minecraftAccessToken, uuid, xuid, accountName;
        private Lease(JSONObject json) throws Exception {
            leaseId = required(json, "leaseId");
            username = required(json, "username");
            minecraftAccessToken = required(json, "minecraftAccessToken");
            uuid = required(json, "uuid");
            xuid = json.optString("xuid", "");
            accountName = json.optString("accountName", username);
        }
    }

    public AccountPoolClient(Context context) throws Exception {
        app = context.getApplicationContext();
        prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        ensureKey();
        if (prefs.getString(CLIENT_ID, null) == null) {
            prefs.edit().putString(CLIENT_ID, UUID.randomUUID().toString()).apply();
        }
    }

    public boolean hasDeviceToken() {
        return prefs.getString(DEVICE_TOKEN, null) != null;
    }

    public String getClientId() {
        return prefs.getString(CLIENT_ID, "");
    }

    public boolean isAuthorized() throws Exception {
        try {
            JSONObject result = request("GET", "/v1/launcher/pc/status?clientId=" + getClientId(), null, true);
            return result.optBoolean("authorized", true);
        } catch (ApiException error) {
            if (error.statusCode == 401 || error.statusCode == 404) return false;
            if (error.statusCode == 403 && error.blocked) throw new SecurityException("Dit Chromebook is door een HVMC-beheerder geblokkeerd.", error);
            throw error;
        }
    }

    public void authorize(String code, String deviceName) throws Exception {
        String normalized = code == null ? "" : code.trim().toUpperCase(java.util.Locale.ROOT);
        if (!normalized.matches("[A-Z0-9]{10}")) {
            throw new IllegalArgumentException("Vul de 10-karakter HVMC pc-autorisatiecode in.");
        }
        JSONObject body = new JSONObject();
        body.put("clientId", getClientId());
        body.put("code", normalized);
        body.put("name", deviceName == null || deviceName.trim().isEmpty() ? "HVMC Chromebook" : deviceName.trim());
        JSONObject response = request("POST", "/v1/launcher/pc/register", body, false);
        String token = required(response, "deviceToken");
        if (token.length() < 20) throw new IllegalStateException("Ongeldige apparaat-token ontvangen.");
        prefs.edit().putString(DEVICE_TOKEN, encrypt(token)).apply();
        heartbeat("Android/ChromeOS", "hvmc-android");
    }

    public void heartbeat(String osVersion, String launcherVersion) throws Exception {
        JSONObject body = new JSONObject();
        body.put("clientId", getClientId());
        body.put("osVersion", osVersion);
        body.put("launcherVersion", launcherVersion);
        request("POST", "/v1/launcher/pc/heartbeat", body, true);
    }

    public Lease acquireLease() throws Exception {
        JSONObject body = new JSONObject();
        body.put("clientId", getClientId());
        return new Lease(request("POST", "/v1/launcher/lease/acquire", body, true));
    }

    public void heartbeatLease(Lease lease) throws Exception {
        if (lease == null) throw new IllegalArgumentException("Lease ontbreekt.");
        JSONObject body = new JSONObject();
        body.put("clientId", getClientId());
        body.put("leaseId", lease.leaseId);
        request("POST", "/v1/launcher/lease/heartbeat", body, true);
    }

    public void releaseLease(Lease lease) throws Exception {
        if (lease == null) return;
        JSONObject body = new JSONObject();
        body.put("clientId", getClientId());
        body.put("leaseId", lease.leaseId);
        Exception last = null;
        for (int attempt = 1; attempt <= 3; attempt++) {
            try {
                request("POST", "/v1/launcher/lease/release", body, true);
                return;
            } catch (Exception error) {
                last = error;
                if (attempt < 3) Thread.sleep(attempt * 500L);
            }
        }
        throw new IllegalStateException("HVMC-account kon niet worden vrijgegeven; server-side lease expiry blijft actief.", last);
    }

    private JSONObject request(String method, String path, JSONObject body, boolean authorized) throws Exception {
        HttpURLConnection connection = (HttpURLConnection) new URL(API + path).openConnection();
        connection.setRequestMethod(method);
        connection.setConnectTimeout(TIMEOUT_MS);
        connection.setReadTimeout(TIMEOUT_MS);
        connection.setRequestProperty("Accept", "application/json");
        connection.setRequestProperty("x-hvmc-client-id", getClientId());
        if (authorized) {
            String token = decrypt(prefs.getString(DEVICE_TOKEN, null));
            if (token == null || token.isEmpty()) throw new IllegalStateException("Chromebook is nog niet geautoriseerd.");
            connection.setRequestProperty("x-hvmc-device-token", token);
        }
        if (body != null) {
            connection.setDoOutput(true);
            connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
            try (OutputStream out = connection.getOutputStream()) {
                out.write(body.toString().getBytes(StandardCharsets.UTF_8));
            }
        }
        try {
            int status = connection.getResponseCode();
            InputStream stream = status >= 200 && status < 300 ? connection.getInputStream() : connection.getErrorStream();
            StringBuilder text = new StringBuilder();
            if (stream != null) {
                try (BufferedReader reader = new BufferedReader(new InputStreamReader(stream, StandardCharsets.UTF_8))) {
                    String line;
                    while ((line = reader.readLine()) != null) text.append(line);
                }
            }
            JSONObject json = text.length() == 0 ? new JSONObject() : new JSONObject(text.toString());
            if (status < 200 || status >= 300) {
                if (status == 403 && json.optBoolean("blocked", false)) {
                    throw new SecurityException("Dit Chromebook is door een HVMC-beheerder geblokkeerd.");
                }
                throw new ApiException(status, json.optString("error", "HVMC-accountserver fout (HTTP " + status + ")."), json.optBoolean("blocked", false));
            }
            return json;
        } finally {
            connection.disconnect();
        }
    }

    private static String required(JSONObject json, String key) throws Exception {
        String value = json.optString(key, "");
        if (value.trim().isEmpty() || "null".equals(value)) throw new IllegalStateException("HVMC-response mist veld: " + key);
        return value;
    }

    private static void ensureKey() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (store.containsAlias(KEY_ALIAS)) return;
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setRandomizedEncryptionRequired(true)
                .build());
        generator.generateKey();
    }

    private static SecretKey key() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        return ((SecretKey) store.getKey(KEY_ALIAS, null));
    }

    private static String encrypt(String plain) throws Exception {
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, key());
        byte[] encrypted = cipher.doFinal(plain.getBytes(StandardCharsets.UTF_8));
        return Base64.encodeToString(cipher.getIV(), Base64.NO_WRAP) + ":" +
                Base64.encodeToString(encrypted, Base64.NO_WRAP);
    }

    private static String decrypt(String stored) throws Exception {
        if (stored == null || stored.isEmpty()) return null;
        String[] parts = stored.split(":", 2);
        if (parts.length != 2) throw new IllegalStateException("Opgeslagen apparaat-token is ongeldig.");
        byte[] iv = Base64.decode(parts[0], Base64.NO_WRAP);
        byte[] ciphertext = Base64.decode(parts[1], Base64.NO_WRAP);
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, key(), new GCMParameterSpec(128, iv));
        return new String(cipher.doFinal(ciphertext), StandardCharsets.UTF_8);
    }
}
