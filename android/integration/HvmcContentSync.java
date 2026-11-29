package net.kdt.pojavlaunch;

import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.TimeUnit;

/**
 * Installs only the centrally approved HVMC content-index release.
 * Managed files are downloaded to temporary siblings, Git-blob-SHA1 checked,
 * and atomically renamed. Files outside the previous/next managed manifests
 * are never removed.
 *
 * Invoke from the launch worker thread, never the UI thread.
 */
public final class HvmcContentSync {
    private static final String API = "https://accounts.hvmc.nl/v1/launcher/releases/modpack/current";
    private static final String REPO = "Bendemen-Studios/HVMC";
    private static final int CONNECT_TIMEOUT = 15000;
    private static final int READ_TIMEOUT = 90000;

    private HvmcContentSync() {}

    public static String sync(File minecraftRoot) throws Exception {
        if (android.os.Looper.myLooper() == android.os.Looper.getMainLooper()) {
            throw new IllegalStateException("HVMC-content synchronisatie moet op een worker thread draaien.");
        }
        if (minecraftRoot == null) throw new IllegalArgumentException("Minecraft-map ontbreekt.");
        if (!minecraftRoot.exists() && !minecraftRoot.mkdirs()) {
            throw new IllegalStateException("Minecraft-map kan niet worden aangemaakt.");
        }

        JSONObject approved = getJson(API);
        String version = required(approved, "version");
        String sourceRef = required(approved, "sourceRef");
        String minecraftVersion = required(approved, "minecraftVersion");
        String fabricProfileId = required(approved, "fabricProfile");
        String contentFolder = required(approved, "contentFolder");
        if (!contentFolder.matches("^(26\\.2|26\\.3|experimental)$")) throw new IllegalStateException("Ongeldig HVMC-contentkanaal.");
        if (!fabricProfileId.startsWith("fabric-loader-") || !fabricProfileId.endsWith("-" + minecraftVersion)) {
            throw new IllegalStateException("De goedgekeurde Fabric-versie komt niet overeen met de Minecraft-versie uit de modlijst.");
        }
        if (!sourceRef.matches("(?i)^[a-f0-9]{40}$")) {
            throw new IllegalStateException("HVMC-release bevat geen geldige commit-SHA.");
        }

        String indexUrl = "https://raw.githubusercontent.com/" + REPO + "/" + sourceRef + "/content-index.json";
        JSONObject index = getJson(indexUrl);
        JSONArray allFiles = index.optJSONArray("files");
        if (allFiles == null || allFiles.length() == 0) {
            throw new IllegalStateException("De goedgekeurde HVMC content-index is leeg.");
        }
        String prefix = "content/" + contentFolder + "/";
        JSONArray files = new JSONArray();
        for (int i = 0; i < allFiles.length(); i++) {
            JSONObject original = allFiles.getJSONObject(i);
            String remotePath = required(original, "path");
            if (!remotePath.startsWith(prefix)) continue;
            JSONObject selected = new JSONObject(original.toString());
            selected.put("path", "content/" + remotePath.substring(prefix.length()));
            selected.put("remotePath", remotePath);
            files.put(selected);
        }
        if (files.length() == 0) throw new IllegalStateException("Het gekozen HVMC-contentkanaal bevat geen bestanden.");

        File stateDir = new File(minecraftRoot, ".hvmc");
        if (!stateDir.exists() && !stateDir.mkdirs()) throw new IllegalStateException("HVMC-statusmap kan niet worden aangemaakt.");
        File manifestFile = new File(stateDir, "content-manifest.json");
        JSONObject previousManifest = readManifestJson(manifestFile);
        Map<String, String> previous = readManifest(previousManifest);
        long lastIntegrityCheck = previousManifest == null ? 0L : previousManifest.optLong("lastIntegrityCheck", 0L);
        boolean integrityCheckDue = System.currentTimeMillis() - lastIntegrityCheck >= TimeUnit.HOURS.toMillis(24);
        Map<String, String> current = new HashMap<>();
        Set<String> remotePaths = new HashSet<>();

        for (int i = 0; i < files.length(); i++) {
            JSONObject entry = files.getJSONObject(i);
            String sourcePath = required(entry, "path");
            String sha = required(entry, "sha").toLowerCase(java.util.Locale.ROOT);
            String relative = safeRelative(sourcePath);
            if (!sha.matches("^[a-f0-9]{40}$")) throw new IllegalStateException("Ongeldige SHA voor " + relative);
            if (!remotePaths.add(relative)) throw new IllegalStateException("Dubbel pad in content-index: " + relative);
            current.put(relative, sha);

            File destination = new File(minecraftRoot, relative);
            if (!destination.getCanonicalPath().startsWith(minecraftRoot.getCanonicalPath() + File.separator)) {
                throw new SecurityException("Content-pad ontsnapt uit Minecraft-map: " + relative);
            }
            boolean manifestMatches = sha.equals(previous.get(relative));
            boolean mustDownload = !destination.isFile();
            if (!mustDownload && (!manifestMatches || integrityCheckDue)) {
                mustDownload = !verifyGitBlob(destination, sha);
            }
            if (mustDownload) {
                String remotePath = entry.optString("remotePath", sourcePath);
                String download = "https://raw.githubusercontent.com/" + REPO + "/" + sourceRef + "/" + remotePath;
                downloadVerified(download, destination, sha);
            }
        }

        // Only remove paths that were owned by the previous HVMC manifest.
        for (String oldPath : previous.keySet()) {
            if (!current.containsKey(oldPath)) {
                File obsolete = new File(minecraftRoot, oldPath);
                if (obsolete.getCanonicalPath().startsWith(minecraftRoot.getCanonicalPath() + File.separator)) {
                    if (obsolete.isFile() && !obsolete.delete()) Log.w("HVMC", "Kon oud beheerd bestand niet verwijderen: " + oldPath);
                }
            }
        }

        JSONObject manifest = new JSONObject();
        manifest.put("version", version);
        manifest.put("sourceRef", sourceRef);
        manifest.put("lastIntegrityCheck", integrityCheckDue ? System.currentTimeMillis() : lastIntegrityCheck);
        JSONArray entries = new JSONArray();
        java.util.List<String> sorted = new java.util.ArrayList<>(current.keySet());
        java.util.Collections.sort(sorted);
        for (String relative : sorted) {
            JSONObject item = new JSONObject();
            item.put("path", relative);
            item.put("sha", current.get(relative));
            entries.put(item);
        }
        manifest.put("files", entries);
        writeAtomic(manifestFile, manifest.toString().getBytes(StandardCharsets.UTF_8));
        File fabricProfile = new File(minecraftRoot, "versions/" + fabricProfileId + "/" + fabricProfileId + ".json");
        if (!fabricProfile.isFile()) {
            installFabricProfile(fabricProfile, fabricProfileId, minecraftVersion);
        }
        Log.i("HVMC", "Centrale modpackrelease " + version + " voor Minecraft " + minecraftVersion + " is gecontroleerd en gesynchroniseerd.");
        return fabricProfileId;
    }

    private static void installFabricProfile(File destination, String profileId, String minecraftVersion) throws Exception {
        String prefix = "fabric-loader-";
        String suffix = "-" + minecraftVersion;
        if (!profileId.startsWith(prefix) || !profileId.endsWith(suffix)) {
            throw new IllegalStateException("Ongeldige Fabric-profielnaam: " + profileId);
        }
        String loaderVersion = profileId.substring(prefix.length(), profileId.length() - suffix.length());
        if (loaderVersion.isEmpty()) throw new IllegalStateException("Fabric Loader-versie ontbreekt.");
        String address = "https://meta.fabricmc.net/v2/versions/loader/"
                + java.net.URLEncoder.encode(minecraftVersion, "UTF-8") + "/"
                + java.net.URLEncoder.encode(loaderVersion, "UTF-8") + "/profile/json";
        HttpURLConnection connection = (HttpURLConnection) new URL(address).openConnection();
        connection.setConnectTimeout(CONNECT_TIMEOUT);
        connection.setReadTimeout(READ_TIMEOUT);
        connection.setRequestProperty("Accept", "application/json");
        try {
            int status = connection.getResponseCode();
            InputStream stream = status >= 200 && status < 300 ? connection.getInputStream() : connection.getErrorStream();
            byte[] bytes = readAll(stream);
            if (status < 200 || status >= 300) {
                throw new IllegalStateException("Fabric Meta gaf HTTP " + status + " terug bij het ophalen van het profiel.");
            }
            JSONObject profile = new JSONObject(new String(bytes, StandardCharsets.UTF_8));
            if (!profileId.equals(profile.optString("id")) ||
                    !minecraftVersion.equals(profile.optString("inheritsFrom")) ||
                    profile.optString("mainClass").isEmpty() ||
                    profile.optJSONArray("libraries") == null) {
                throw new IllegalStateException("Fabric Meta leverde een ongeldig profiel voor Minecraft " + minecraftVersion + ".");
            }
            File parent = destination.getParentFile();
            if (parent == null || (!parent.exists() && !parent.mkdirs())) {
                throw new IllegalStateException("Fabric-profielmap kan niet worden aangemaakt.");
            }
            writeAtomic(destination, bytes);
        } finally {
            connection.disconnect();
        }
    }

    private static JSONObject getJson(String address) throws Exception {
        HttpURLConnection connection = (HttpURLConnection) new URL(address).openConnection();
        connection.setConnectTimeout(CONNECT_TIMEOUT);
        connection.setReadTimeout(READ_TIMEOUT);
        connection.setRequestProperty("Accept", "application/json");
        try {
            int status = connection.getResponseCode();
            InputStream stream = status >= 200 && status < 300 ? connection.getInputStream() : connection.getErrorStream();
            byte[] bytes = readAll(stream);
            if (status < 200 || status >= 300) {
                throw new IllegalStateException("HVMC-contentserver gaf HTTP " + status + " terug.");
            }
            return new JSONObject(new String(bytes, StandardCharsets.UTF_8));
        } finally {
            connection.disconnect();
        }
    }

    private static JSONObject readManifestJson(File file) {
        if (!file.isFile()) return null;
        try {
            return new JSONObject(new String(readAll(new FileInputStream(file)), StandardCharsets.UTF_8));
        } catch (Exception error) {
            Log.w("HVMC", "Oud contentmanifest kon niet worden gelezen; bestanden worden opnieuw gecontroleerd.");
            return null;
        }
    }

    private static Map<String, String> readManifest(JSONObject manifest) {
        Map<String, String> result = new HashMap<>();
        if (manifest == null) return result;
        try {
            JSONArray files = manifest.optJSONArray("files");
            if (files == null) return result;
            for (int i = 0; i < files.length(); i++) {
                JSONObject item = files.getJSONObject(i);
                String path = safeRelative(item.getString("path"));
                String sha = item.getString("sha").toLowerCase(java.util.Locale.ROOT);
                if (sha.matches("^[a-f0-9]{40}$")) result.put(path, sha);
            }
        } catch (Exception error) {
            result.clear();
        }
        return result;
    }

    private static void downloadVerified(String address, File destination, String expectedSha) throws Exception {
        File parent = destination.getParentFile();
        if (parent == null || (!parent.exists() && !parent.mkdirs())) throw new IllegalStateException("Contentmap kan niet worden aangemaakt.");
        File temporary = new File(parent, destination.getName() + ".hvmc-download");
        Exception last = null;
        for (int attempt = 1; attempt <= 3; attempt++) {
            HttpURLConnection connection = null;
            try {
                connection = (HttpURLConnection) new URL(address).openConnection();
                connection.setConnectTimeout(CONNECT_TIMEOUT);
                connection.setReadTimeout(READ_TIMEOUT);
                connection.setRequestProperty("Accept", "*/*");
                int status = connection.getResponseCode();
                if (status < 200 || status >= 300) throw new IllegalStateException("Download gaf HTTP " + status + " terug.");
                try (InputStream input = new BufferedInputStream(connection.getInputStream());
                     FileOutputStream raw = new FileOutputStream(temporary);
                     BufferedOutputStream output = new BufferedOutputStream(raw)) {
                    byte[] buffer = new byte[64 * 1024];
                    int count;
                    while ((count = input.read(buffer)) != -1) output.write(buffer, 0, count);
                    output.flush();
                    raw.getFD().sync();
                }
                if (!verifyGitBlob(temporary, expectedSha)) throw new SecurityException("Git SHA-controle mislukt voor " + destination.getName());
                File backup = new File(parent, destination.getName() + ".hvmc-backup");
                if (backup.exists() && !backup.delete()) throw new IllegalStateException("Oude back-up kan niet worden opgeruimd.");
                boolean hadDestination = destination.exists();
                if (hadDestination && !destination.renameTo(backup)) throw new IllegalStateException("Bestaand bestand kan niet veilig worden vervangen.");
                if (!temporary.renameTo(destination)) {
                    if (hadDestination) backup.renameTo(destination);
                    throw new IllegalStateException("Download kan niet atomair worden geplaatst.");
                }
                if (backup.exists()) backup.delete();
                return;
            } catch (Exception error) {
                last = error;
                if (temporary.exists()) temporary.delete();
                if (error instanceof SecurityException) throw error;
                if (attempt < 3) Thread.sleep(attempt * 1500L);
            } finally {
                if (connection != null) connection.disconnect();
            }
        }
        throw new IllegalStateException("HVMC-download mislukt: " + address, last);
    }

    private static boolean verifyGitBlob(File file, String expected) {
        try (InputStream input = new BufferedInputStream(new FileInputStream(file))) {
            MessageDigest digest = MessageDigest.getInstance("SHA-1");
            long length = file.length();
            digest.update(("blob " + length + "\0").getBytes(StandardCharsets.US_ASCII));
            byte[] buffer = new byte[64 * 1024];
            int count;
            while ((count = input.read(buffer)) != -1) digest.update(buffer, 0, count);
            StringBuilder hex = new StringBuilder();
            for (byte value : digest.digest()) hex.append(String.format(java.util.Locale.ROOT, "%02x", value & 0xff));
            return expected.equalsIgnoreCase(hex.toString());
        } catch (Exception ignored) {
            return false;
        }
    }

    private static void writeAtomic(File destination, byte[] bytes) throws Exception {
        File temporary = new File(destination.getParentFile(), destination.getName() + ".tmp");
        try (FileOutputStream output = new FileOutputStream(temporary)) {
            output.write(bytes);
            output.flush();
            output.getFD().sync();
        }
        File backup = new File(destination.getParentFile(), destination.getName() + ".bak");
        if (backup.exists() && !backup.delete()) throw new IllegalStateException("Oude HVMC-manifestback-up kan niet worden opgeruimd.");
        boolean hadDestination = destination.exists();
        if (hadDestination && !destination.renameTo(backup)) throw new IllegalStateException("Bestaand HVMC-manifest kan niet worden vervangen.");
        if (!temporary.renameTo(destination)) {
            if (hadDestination) backup.renameTo(destination);
            throw new IllegalStateException("HVMC-manifest kan niet atomair worden geplaatst.");
        }
        if (backup.exists()) backup.delete();
    }

    private static String safeRelative(String sourcePath) {
        String normalized = sourcePath.replace('\\', '/');
        if (!normalized.startsWith("content/")) throw new SecurityException("Ongeldig HVMC-contentpad.");
        String relative = normalized.substring("content/".length());
        if (relative.isEmpty() || relative.startsWith("/") || relative.contains(":")) throw new SecurityException("Onveilig HVMC-contentpad.");
        for (String part : relative.split("/")) {
            if (part.isEmpty() || part.equals(".") || part.equals("..")) throw new SecurityException("Onveilig HVMC-contentpad.");
        }
        return relative;
    }

    private static String required(JSONObject json, String key) {
        String value = json.optString(key, "");
        if (value.trim().isEmpty() || "null".equals(value)) throw new IllegalStateException("HVMC-response mist veld: " + key);
        return value;
    }

    private static byte[] readAll(InputStream input) throws Exception {
        if (input == null) return new byte[0];
        try (InputStream source = input; ByteArrayOutputStream output = new ByteArrayOutputStream()) {
            byte[] buffer = new byte[16 * 1024];
            int count;
            while ((count = source.read(buffer)) != -1) output.write(buffer, 0, count);
            return output.toByteArray();
        }
    }
}
