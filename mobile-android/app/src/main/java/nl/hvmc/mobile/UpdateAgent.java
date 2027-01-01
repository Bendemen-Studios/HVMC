package nl.hvmc.mobile;
import android.app.*;
import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import android.os.Build;
import androidx.core.content.FileProvider;
import java.net.*;
import java.io.*;
import java.security.MessageDigest;
import java.util.*;
import org.json.JSONObject;

final class UpdateAgent {
    record Release(String version,String tag,String publishedAt) {}
    static int versionCode(String s){
        if(!s.matches("[0-9]{1,4}\\.[0-9]{1,3}"))throw new IllegalArgumentException("Invalid version");
        String[] p=s.split("\\.");return Integer.parseInt(p[0])*100000+Integer.parseInt(p[1])*100;
    }
    static Release selected()throws Exception{
        Api.Reply reply=Api.request("/v1/launcher/releases/launcher/current?check="+UUID.randomUUID(),null,null);
        if(reply.status()!=200)return null;
        JSONObject b=reply.body();String v=b.getString("version"),tag=b.getString("sourceRef");
        if(!tag.equals("v"+v)||versionCode(v)<=versionCode(BuildConfig.VERSION_NAME))return null;
        return new Release(v,tag,b.optString("publishedAt",""));
    }
    private static HttpURLConnection connect(String address)throws Exception{
        HttpURLConnection c=(HttpURLConnection)new URL(address).openConnection();c.setConnectTimeout(15000);c.setReadTimeout(60000);c.setInstanceFollowRedirects(true);
        if(c.getResponseCode()!=200){c.disconnect();throw new IOException("Release asset not available");}
        if(!"https".equals(c.getURL().getProtocol())){c.disconnect();throw new IOException("Unsafe download redirect");}
        return c;
    }
    private static String checksum(Release r)throws Exception{
        HttpURLConnection c=connect(Api.RELEASE+r.tag()+"/"+BuildConfig.RELEASE_ASSET+".sha256");
        try(InputStream in=c.getInputStream()){
            String line=new String(Api.readBounded(in,4096),java.nio.charset.StandardCharsets.UTF_8).trim();
            String[] parts=line.split("\\s+");if(parts.length!=2||!parts[0].matches("(?i)[0-9a-f]{64}")||!parts[1].replaceFirst("^\\*","").equals(BuildConfig.RELEASE_ASSET))throw new IOException("Invalid checksum");return parts[0].toLowerCase(Locale.ROOT);
        }finally{c.disconnect();}
    }
    private static String hex(byte[] bytes){StringBuilder s=new StringBuilder();for(byte b:bytes)s.append(String.format(Locale.ROOT,"%02x",b&255));return s.toString();}
    private static String digest(File file)throws Exception{
        MessageDigest md=MessageDigest.getInstance("SHA-256");try(InputStream in=new FileInputStream(file)){byte[] b=new byte[65536];int n;while((n=in.read(b))!=-1)md.update(b,0,n);}return hex(md.digest());
    }
    interface Progress { void report(String phase,long bytes,long total); }
    static File download(Context context,Release release)throws Exception{
        return download(context,release,(phase,bytes,total)->{});
    }
    static synchronized File download(Context context,Release release,Progress progress)throws Exception{
        progress.report("checking",0,-1);
        if(BuildConfig.DEBUG)throw new IOException("Preview builds require manual installation");
        File dir=new File(context.getCacheDir(),"updates");if(!dir.exists()&&!dir.mkdirs())throw new IOException("Cache unavailable");
        File apk=new File(dir,release.tag()+".apk");File partial=new File(dir,"download.part");
        for(File f:Objects.requireNonNull(dir.listFiles()))if(f.getName().endsWith(".apk")&&!f.equals(apk))f.delete();
        String expected=checksum(release);
        if(!apk.exists()||!digest(apk).equals(expected)){
            if(!release.equals(selected()))throw new IOException("Selected release changed");
            HttpURLConnection c=connect(Api.RELEASE+release.tag()+"/"+BuildConfig.RELEASE_ASSET);
            try {
                long length=c.getContentLengthLong(), last=0, bytes=0;
                progress.report("downloading",0,length);
                try(InputStream in=c.getInputStream();OutputStream out=new FileOutputStream(partial)){
                    byte[] buffer=new byte[65536];int n;
                    while((n=in.read(buffer))!=-1){bytes+=n;if(bytes>250_000_000L)throw new IOException("APK too large");out.write(buffer,0,n);
                        long now=android.os.SystemClock.elapsedRealtime();
                        if(now-last>=250){progress.report("downloading",bytes,length);last=now;}
                    }
                }
                progress.report("downloading",bytes,length);
                progress.report("verifying",0,-1);
                if(!digest(partial).equals(expected))throw new IOException("SHA-256 mismatch");
                if(!partial.renameTo(apk))throw new IOException("Cannot stage APK");
            }finally{c.disconnect();partial.delete();}
        }
        progress.report("verifying",0,-1);
        PackageManager pm=context.getPackageManager();
        int flags=Build.VERSION.SDK_INT>=28?PackageManager.GET_SIGNING_CERTIFICATES:PackageManager.GET_SIGNATURES;
        PackageInfo running=pm.getPackageInfo(context.getPackageName(),flags),incoming=pm.getPackageArchiveInfo(apk.getAbsolutePath(),flags);
        if(incoming==null||!context.getPackageName().equals(incoming.packageName)||!release.version().equals(incoming.versionName)||incoming.versionCode<=running.versionCode)throw new IOException("Wrong APK package or version");
        Signature[] a=Build.VERSION.SDK_INT>=28?running.signingInfo.getApkContentsSigners():running.signatures;
        Signature[] b=Build.VERSION.SDK_INT>=28?incoming.signingInfo.getApkContentsSigners():incoming.signatures;
        if(!new HashSet<>(Arrays.asList(a)).equals(new HashSet<>(Arrays.asList(b))))throw new IOException("APK signature mismatch");
        if(!release.equals(selected()))throw new IOException("Selected release changed");
        return apk;
    }
    static void install(Activity activity,File apk){
        Uri uri=FileProvider.getUriForFile(activity,activity.getPackageName()+".updates",apk);
        Intent intent=new Intent(Intent.ACTION_VIEW).setDataAndType(uri,"application/vnd.android.package-archive").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        activity.startActivity(intent);
    }
}
