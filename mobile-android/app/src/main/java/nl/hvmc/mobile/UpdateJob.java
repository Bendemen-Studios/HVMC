package nl.hvmc.mobile;
import android.app.*;
import android.app.job.*;
import android.content.*;
import android.os.Build;
import java.util.concurrent.*;
public final class UpdateJob extends JobService {
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private Future<?> task;
    static void schedule(Context context){
        if(BuildConfig.DEBUG)return;
        JobScheduler js=context.getSystemService(JobScheduler.class);
        if(js.getPendingJob(712)==null)js.schedule(new JobInfo.Builder(712,new ComponentName(context,UpdateJob.class)).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setPeriodic(30*60*1000L).setPersisted(true).build());
    }
    @Override public boolean onStartJob(JobParameters params){
        task=worker.submit(()->{try{
            UpdateAgent.Release r=UpdateAgent.selected();if(r!=null&&!r.version().equals(getSharedPreferences("updates",MODE_PRIVATE).getString("notified",""))&&!Thread.currentThread().isInterrupted()){
                NotificationManager nm=getSystemService(NotificationManager.class);
                nm.createNotificationChannel(new NotificationChannel("updates","HVMC updates",NotificationManager.IMPORTANCE_DEFAULT));
                if(Build.VERSION.SDK_INT<33||checkSelfPermission("android.permission.POST_NOTIFICATIONS")==android.content.pm.PackageManager.PERMISSION_GRANTED){
                    PendingIntent pi=PendingIntent.getActivity(this,0,new Intent(this,MainActivity.class),PendingIntent.FLAG_UPDATE_CURRENT|PendingIntent.FLAG_IMMUTABLE);
                    nm.notify(712,new Notification.Builder(this,"updates").setSmallIcon(android.R.drawable.stat_sys_download_done).setContentTitle("HVMC "+r.version()).setContentText("Update available / Update beschikbaar").setContentIntent(pi).setAutoCancel(true).build());
                    getSharedPreferences("updates",MODE_PRIVATE).edit().putString("notified",r.version()).apply();
                }
            }
        }catch(Exception ignored){}finally{jobFinished(params,false);}});return true;
    }
    @Override public boolean onStopJob(JobParameters p){if(task!=null)task.cancel(true);return true;}
    @Override public void onDestroy(){worker.shutdownNow();super.onDestroy();}
}
