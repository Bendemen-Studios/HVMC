package nl.hvmc.mobile;
import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.net.Uri;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.widget.*;
import org.json.JSONObject;
import java.util.concurrent.*;
import java.util.UUID;

public final class MainActivity extends Activity {
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private final Handler timer=new Handler(Looper.getMainLooper());
    private DeviceVault vault; private TextView status, updateStatus;
    private Button activate, play, update, refresh;
    private EditText code;
    private boolean en,active,authorized,busy,checkingUpdate;
    private UpdateAgent.Release pending;
    private String tr(String nl,String eng){return en?eng:nl;}
    private final Runnable tick=new Runnable(){public void run(){if(active){checkLicense(false);timer.postDelayed(this,15000);}}};
    @Override public void onCreate(Bundle saved){
        super.onCreate(saved);vault=new DeviceVault(this);en=getPreferences(MODE_PRIVATE).getBoolean("english",false);
        buildUi();UpdateJob.schedule(this);
    }
    private void buildUi(){
        ScrollView scroll=new ScrollView(this);scroll.setFillViewport(true);scroll.setBackgroundColor(Color.rgb(247,245,239));
        LinearLayout outer=new LinearLayout(this);outer.setOrientation(LinearLayout.VERTICAL);outer.setPadding(dp(24),dp(24),dp(24),dp(24));outer.setGravity(Gravity.CENTER_HORIZONTAL);
        LinearLayout root=new LinearLayout(this);root.setOrientation(LinearLayout.VERTICAL);
        outer.addView(root,new LinearLayout.LayoutParams(Math.min(getResources().getDisplayMetrics().widthPixels-dp(48),dp(620)), -2));scroll.addView(outer);
        TextView title=new TextView(this);title.setText("HVMC  /  "+BuildConfig.PLATFORM_NAME);title.setTextSize(30);title.setTextColor(0xff20251f);root.addView(title);
        TextView version=new TextView(this);version.setText("v"+BuildConfig.VERSION_NAME);root.addView(version);
        Button language=button(en?"Nederlands":"English",root);language.setOnClickListener(v->{en=!en;getPreferences(MODE_PRIVATE).edit().putBoolean("english",en).apply();buildUi();checkLicense(false);checkUpdate(false);});
        status=new TextView(this);status.setTextSize(18);status.setPadding(0,dp(20),0,dp(16));status.setText(tr("Licentie controleren…","Checking license…"));root.addView(status);
        code=new EditText(this);code.setHint(tr("Licentiecode of activatielink","License code or activation link"));code.setSingleLine(true);root.addView(code);
        activate=button(tr("Licentie activeren","Activate license"),root);activate.setOnClickListener(v->register());
        refresh=button(tr("Licentie controleren","Check license"),root);refresh.setOnClickListener(v->checkLicense(false));
        play=button(tr("Minecraft openen","Open Minecraft"),root);play.setEnabled(false);play.setOnClickListener(v->checkLicense(true));
        TextView note=new TextView(this);note.setText(tr("Minecraft Bedrock moet apart geïnstalleerd zijn. Je gebruikt je eigen Microsoft-account; de Java-accountpool werkt niet in de officiële mobiele Minecraft-app.","Minecraft Bedrock must be installed separately. Use your own Microsoft account; the Java account pool cannot sign into the official mobile Minecraft app."));note.setTextSize(15);note.setPadding(0,dp(12),0,dp(20));root.addView(note);
        updateStatus=new TextView(this);updateStatus.setText(tr("Updates","Updates"));root.addView(updateStatus);
        update=button(tr("Controleren op updates","Check for updates"),root);update.setOnClickListener(v->{if(pending!=null)download();else checkUpdate(true);});
        Button site=button("hvmc.nl",root);site.setOnClickListener(v->startActivity(new Intent(Intent.ACTION_VIEW,Uri.parse("https://hvmc.nl/"))));
        setContentView(scroll);
        if(Build.VERSION.SDK_INT>=30)scroll.setOnApplyWindowInsetsListener((view,insets)->{android.graphics.Insets bars=insets.getInsets(WindowInsets.Type.systemBars());view.setPadding(bars.left,bars.top,bars.right,bars.bottom);return insets;});
    }
    private int dp(int d){return (int)(d*getResources().getDisplayMetrics().density+.5f);}
    private Button button(String text,LinearLayout root){
        Button b=new Button(this);b.setText(text);b.setAllCaps(false);b.setTextColor(0xff211b0e);b.setBackgroundTintList(android.content.res.ColorStateList.valueOf(0xffdfb54d));
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-1,dp(54));lp.topMargin=dp(8);root.addView(b,lp);return b;
    }
    @Override protected void onResume(){super.onResume();active=true;timer.removeCallbacks(tick);timer.post(tick);checkUpdate(false);}
    @Override protected void onPause(){active=false;timer.removeCallbacks(tick);super.onPause();}
    @Override protected void onDestroy(){timer.removeCallbacksAndMessages(null);worker.shutdownNow();super.onDestroy();}
    private void render(boolean ok,boolean requiresCode,String info){
        authorized=ok;status.setText(info);play.setEnabled(ok);activate.setEnabled(requiresCode);code.setEnabled(requiresCode);if(ok)code.setText("");
    }
    private void register(){
        if(busy)return;String input=code.getText().toString();busy=true;activate.setEnabled(false);
        worker.submit(()->{try{
            JSONObject data=new JSONObject().put("clientId",vault.id()).put("code",Api.code(input)).put("name","HVMC "+BuildConfig.PLATFORM_NAME+" "+Build.MODEL);
            Api.Reply res=Api.request("/v1/launcher/pc/register",null,data);
            if(res.status()!=200)throw new IllegalStateException(res.body().optString("error","Activation failed"));
            String token=res.body().getString("deviceToken");if(!token.matches("[A-Za-z0-9_-]{20,200}"))throw new IllegalStateException("Invalid device token");
            vault.save(token);
            runOnUiThread(()->{busy=false;code.setText("");checkLicense(false);});
        }catch(Exception e){runOnUiThread(()->{busy=false;render(false,true,tr("Activeren mislukt. Controleer de code of vraag je beheerder.","Activation failed. Check the code or contact your administrator."));});}});
    }
    private void checkLicense(boolean open){
        if(busy)return;
        busy=true;play.setEnabled(false);
        worker.submit(()->{try{
            String token=vault.token();
            if(token.isEmpty()){runOnUiThread(()->{busy=false;render(false,true,tr("Activeer je apparaatlicentie.","Activate your device license."));});return;}
            JSONObject data=new JSONObject().put("clientId",vault.id()).put("osVersion",BuildConfig.PLATFORM_NAME+" "+Build.VERSION.RELEASE).put("launcherVersion",BuildConfig.VERSION_NAME);
            Api.Reply res=Api.request("/v1/launcher/pc/heartbeat",token,data);
            boolean valid=res.status()==200&&res.body().optBoolean("ok");
            boolean revoked=res.body().optBoolean("licenseRevoked")||(res.body().optBoolean("codeRequired")&&!res.body().optBoolean("blocked"));
            if(revoked)vault.clear();
            runOnUiThread(()->{busy=false;render(valid,revoked,valid?tr("Licentie actief","License active"):revoked?tr("Licentie ingetrokken of ongeldig.","License revoked or invalid."):res.body().optBoolean("blocked")?tr("Apparaat geblokkeerd door beheerder.","Device blocked by administrator."):tr("Licentie niet beschikbaar. Probeer opnieuw.","License unavailable. Try again."));
                if(valid&&open&&active)openMinecraft();});
        }catch(Exception e){runOnUiThread(()->{busy=false;render(false,false,tr("Verbinding of veilige opslag niet beschikbaar.","Connection or secure storage unavailable."));});}});
    }
    private void openMinecraft(){
        Intent intent=getPackageManager().getLaunchIntentForPackage("com.mojang.minecraftpe");
        if(intent!=null)startActivity(intent);
        else new AlertDialog.Builder(this).setMessage(tr("Installeer eerst Minecraft Bedrock.","Install Minecraft Bedrock first.")).setPositiveButton("OK",null).show();
    }
    private void checkUpdate(boolean explicit){
        if(checkingUpdate)return;checkingUpdate=true;
        worker.submit(()->{try{UpdateAgent.Release selected=UpdateAgent.selected();runOnUiThread(()->{
            checkingUpdate=false;pending=selected;
            updateStatus.setText(selected==null?tr("Geen nieuwe goedgekeurde versie.","No newer approved version."):tr("Update beschikbaar: ","Update available: ")+selected.version());
            update.setText(selected==null?tr("Controleren op updates","Check for updates"):tr("Update installeren","Install update"));update.setEnabled(true);
            if(explicit&&Build.VERSION.SDK_INT>=33&&checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},2);
        });}catch(Exception e){runOnUiThread(()->{checkingUpdate=false;pending=null;updateStatus.setText(tr("Updatecontrole niet beschikbaar.","Update check unavailable."));update.setEnabled(true);});}});
    }
    private void download(){
        if(checkingUpdate||pending==null)return;
        if(BuildConfig.DEBUG){updateStatus.setText(tr("Preview: installeer de ondertekende release handmatig.","Preview: install the signed release manually."));return;}
        if(!getPackageManager().canRequestPackageInstalls()){
            new AlertDialog.Builder(this).setMessage(tr("Android vereist toestemming voor installatie vanuit deze app. Alleen als je beheerder dit toestaat.","Android requires permission to install from this app. Only enable if your administrator permits it.")).setPositiveButton(tr("Instellingen","Settings"),(d,w)->startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+getPackageName())))).setNegativeButton(tr("Annuleren","Cancel"),null).show();return;
        }
        checkingUpdate=true;update.setEnabled(false);UpdateAgent.Release selected=pending;updateStatus.setText(tr("Download en verificatie…","Downloading and verifying…"));
        worker.submit(()->{try{java.io.File apk=UpdateAgent.download(this,selected);runOnUiThread(()->{checkingUpdate=false;update.setEnabled(true);updateStatus.setText(tr("Gecontroleerde update gereed.","Verified update ready."));if(active)UpdateAgent.install(this,apk);});}
        catch(Exception e){runOnUiThread(()->{checkingUpdate=false;update.setEnabled(true);updateStatus.setText(tr("Update niet geïnstalleerd. Controleer beschikbaarheid en beheerbeleid.","Update not installed. Check availability and management policy."));});}});
    }
}
