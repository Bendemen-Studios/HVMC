package nl.hvmc.mobile;
import org.json.JSONObject;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.io.*;

final class Api {
    static final String BASE="https://accounts.hvmc.nl";
    static final String RELEASE="https://github.com/Bendemen-Studios/HVMC/releases/download/";
    record Reply(int status, JSONObject body) {}
    static Reply request(String path, String token, JSONObject body) throws Exception {
        HttpURLConnection c=(HttpURLConnection)new URL(BASE+path).openConnection();
        c.setConnectTimeout(12000); c.setReadTimeout(12000); c.setInstanceFollowRedirects(false);
        c.setRequestProperty("Accept","application/json");
        if(token!=null&&!token.isEmpty())c.setRequestProperty("x-hvmc-device-token",token);
        try {
            if(body!=null){ c.setRequestMethod("POST");c.setDoOutput(true);c.setRequestProperty("Content-Type","application/json");
                try(OutputStream out=c.getOutputStream()){out.write(body.toString().getBytes(StandardCharsets.UTF_8));} }
            int status=c.getResponseCode();
            InputStream raw=status<400?c.getInputStream():c.getErrorStream();
            if(raw==null)return new Reply(status,new JSONObject());
            try(InputStream in=raw){ return new Reply(status,new JSONObject(new String(readBounded(in,262144),StandardCharsets.UTF_8))); }
        }finally{c.disconnect();}
    }
    static byte[] readBounded(InputStream in,int max)throws IOException{
        ByteArrayOutputStream out=new ByteArrayOutputStream();byte[] buffer=new byte[4096];int n;while((n=in.read(buffer))!=-1){if(out.size()+n>max)throw new IOException("Response too large");out.write(buffer,0,n);}return out.toByteArray();
    }
    static String code(String value) throws Exception {
        String s=value.trim();
        if(s.startsWith("https://")){
            URI u=URI.create(s);
            if(!"accounts.hvmc.nl".equalsIgnoreCase(u.getHost())||!"/activate.html".equals(u.getPath())||u.getUserInfo()!=null||(u.getPort()!=-1&&u.getPort()!=443))throw new Exception("Invalid activation link");
            s=u.getFragment()==null?"":u.getFragment();
        }
        s=s.toUpperCase(java.util.Locale.ROOT);
        if(!s.matches("[A-Z0-9]{10}"))throw new Exception("Invalid activation code");
        return s;
    }
}
