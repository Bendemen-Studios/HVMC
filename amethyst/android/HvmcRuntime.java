package net.kdt.pojavlaunch;

import android.app.*;
import android.content.Context;
import android.os.Build;
import android.os.SystemClock;
import android.widget.EditText;
import android.widget.Toast;
import net.kdt.pojavlaunch.value.MinecraftAccount;
import org.json.JSONObject;
import java.util.Locale;
import java.util.concurrent.*;

public final class HvmcRuntime {
    private static boolean busy;
    private static volatile String secret;
    private static volatile Lease activeLease;
    // The upstream JVM launcher kills the game process after returning. Release first.
    public static void releaseActiveLease() {
        Lease lease=activeLease;
        if(lease!=null)lease.close();
    }
    private static String tr(String nl,String en) {
        return Locale.getDefault().getLanguage().equals("nl") ? nl : en;
    }
    public static String redact(String line) {
        String token=secret;
        return token==null || line==null ? line : line.replace(token,"[REDACTED]");
    }
    private static JSONObject body(DeviceVault vault) throws Exception {
        return new JSONObject().put("clientId",vault.id());
    }
    static String version() { return BuildConfig.VERSION_NAME; }
    static void start(Activity activity) {
        UpdateJob.schedule(activity);
        if (!BuildConfig.DEBUG) new Thread(()->{
            try {
                UpdateAgent.Release r=UpdateAgent.selected();
                if(r!=null) activity.runOnUiThread(()->{
                    if(activity.isFinishing()||activity.isDestroyed())return;
                    new AlertDialog.Builder(activity).setTitle("HVMC "+r.version())
                        .setMessage(tr("Goedgekeurde update beschikbaar.","Approved update available."))
                        .setNegativeButton(android.R.string.cancel,null)
                        .setPositiveButton(tr("Installeren","Install"),(d,w)->new Thread(()->{
                            try { java.io.File apk=UpdateAgent.download(activity,r);
                                activity.runOnUiThread(()->{try{UpdateAgent.install(activity,apk);}catch(Exception e){toast(activity,tr("Installatie niet beschikbaar","Installation unavailable"));}});
                            } catch(Exception e){toast(activity,tr("Update niet beschikbaar","Update unavailable"));}
                        }).start()).show();
                });
            }catch(Exception ignored){}
        }).start();
    }
    static void toast(Activity a,String msg){a.runOnUiThread(()->Toast.makeText(a,msg,Toast.LENGTH_LONG).show());}
    static void activate(Activity a) {
        if(busy)return;
        EditText code=new EditText(a);
        code.setSingleLine(true);code.setHint(tr("Code of uitnodigingslink","Code or invitation link"));
        new AlertDialog.Builder(a).setTitle(tr("HVMC-licentie activeren","Activate HVMC licence"))
            .setView(code).setNegativeButton(android.R.string.cancel,null)
            .setPositiveButton(tr("Activeren","Activate"),(d,w)->{
                busy=true;
                new Thread(()->{
                    try {
                        DeviceVault vault=new DeviceVault(a);
                        Api.Reply reply=Api.request("/v1/launcher/pc/register",null,body(vault)
                            .put("code",Api.code(code.getText().toString())).put("name",Build.MODEL));
                        if(reply.status()!=200||!reply.body().optBoolean("ok"))throw new Exception();
                        String token=reply.body().getString("deviceToken");
                        if(token.isEmpty())throw new Exception();
                        vault.save(token);
                        toast(a,tr("Licentie actief. Druk opnieuw op Spelen.","Licence active. Press Play again."));
                    }catch(Exception e){toast(a,tr("Activatie mislukt. Controleer de code.","Activation failed. Check your code."));}
                    finally{a.runOnUiThread(()->busy=false);}
                }).start();
            }).show();
    }
    static boolean registered(Activity a) {
        try { if(!new DeviceVault(a).token().isEmpty()) return true; } catch(Exception ignored){}
        activate(a);return false;
    }
    static final class Lease implements AutoCloseable {
        final DeviceVault vault; final String deviceToken,id; final MinecraftAccount account;
        final ScheduledExecutorService network=Executors.newSingleThreadScheduledExecutor();
        final ScheduledExecutorService watchdog=Executors.newSingleThreadScheduledExecutor();
        volatile long deadline; volatile boolean closed;
        Lease(Context context) throws Exception {
            vault=new DeviceVault(context);deviceToken=vault.token();
            if(deviceToken.isEmpty())throw new IllegalStateException("HVMC activation required");
            Api.Reply hb=Api.request("/v1/launcher/pc/heartbeat",deviceToken,body(vault)
                .put("osVersion",BuildConfig.PLATFORM_NAME+" "+Build.VERSION.RELEASE).put("launcherVersion",version()));
            if(hb.status()!=200){if(hb.body().optBoolean("licenseRevoked")||(hb.body().optBoolean("codeRequired")&&!hb.body().optBoolean("blocked")))vault.clear();throw new IllegalStateException("HVMC licence unavailable");}
            Api.Reply reply=Api.request("/v1/launcher/lease/acquire",deviceToken,body(vault));
            if(reply.status()!=200)throw new IllegalStateException("No HVMC Minecraft account available");
            JSONObject b=reply.body();id=b.getString("leaseId");
            account=new MinecraftAccount();
            try {
                account.username=b.getString("username");account.profileId=b.getString("uuid");
                account.accessToken=b.getString("minecraftAccessToken");account.isMicrosoft=true;
                account.xuid="";account.expiresAt=System.currentTimeMillis()+b.optLong("expiresIn",3600)*1000;
                if(account.accessToken.isEmpty()||!account.profileId.matches("[0-9a-fA-F-]{32,36}")||!account.username.matches("[A-Za-z0-9_]{1,16}"))throw new IllegalStateException();
                secret=account.accessToken;
                deadline=0;
                renew(); // confirm current lease + deadline before starting JVM
            } catch(Exception e){close();throw new IllegalStateException("HVMC lease invalid");}
            activeLease=this;
            network.scheduleWithFixedDelay(()->{try{renew();}catch(Exception ignored){}},4,4,TimeUnit.SECONDS);
            watchdog.scheduleAtFixedRate(()->{if(!closed&&SystemClock.elapsedRealtime()>=deadline)terminate();},1,1,TimeUnit.SECONDS);
        }
        JSONObject leaseBody() throws Exception{return body(vault).put("leaseId",id);}
        void renew()throws Exception{
            long started=SystemClock.elapsedRealtime();
            Api.Reply r=Api.request("/v1/launcher/lease/heartbeat",deviceToken,leaseBody());
            if(r.status()==403||r.status()==401){
                // An ended Minecraft session is NOT a revoked PC licence.
                if(r.body().optBoolean("licenseRevoked"))vault.clear();
                if(!closed&&deadline>0)terminate();
                throw new IllegalStateException("Minecraft session ended");
            }
            if(r.status()!=200||!r.body().optBoolean("ok"))throw new IllegalStateException();
            // Use the server's actual lease duration, not a hard-coded 12-second timeout.
            // Older servers omit this field; retain their guaranteed 15s minimum.
            long ttl=r.body().optLong("leaseTtlSeconds",15);
            ttl=Math.max(15,Math.min(60,ttl));
            deadline=started+(ttl-2)*1000;
            if(SystemClock.elapsedRealtime()>=deadline)throw new IllegalStateException();
        }
        void terminate(){android.os.Process.killProcess(android.os.Process.myPid());}
        public synchronized void close(){
            if(closed)return;
            closed=true;
            if(activeLease==this)activeLease=null;network.shutdownNow();watchdog.shutdownNow();
            try{Api.request("/v1/launcher/lease/release",deviceToken,leaseBody());}catch(Exception ignored){}
            account.accessToken="0"; // Keep log redaction until the game process exits.
        }
    }
}
