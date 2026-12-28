package app.miniscreen.remote;

import android.app.Activity;
import android.content.SharedPreferences;
import android.net.Uri;
import android.os.Bundle;
import android.view.View;
import android.view.WindowInsets;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.URL;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.regex.Pattern;

/**
 * Окно пульта. Сам интерфейс отдаёт программа на ПК (web/remote.html), поэтому он обновляется
 * вместе с ней. В приложении только поиск компьютера в домашней сети и окно для страницы.
 */
public class MainActivity extends Activity {
    private static final String CONNECT = "file:///android_asset/connect.html";
    private static final int PORT = 5600;
    // Только адреса домашней сети: наружу приложение не ходит.
    private static final Pattern HOME = Pattern.compile(
            "(10(\\.\\d{1,3}){3})|(192\\.168(\\.\\d{1,3}){2})|(172\\.(1[6-9]|2\\d|3[01])(\\.\\d{1,3}){2})");

    private WebView web;
    private SharedPreferences prefs;
    private boolean searching;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getSharedPreferences("pc", MODE_PRIVATE);
        getWindow().setStatusBarColor(0xff0e1016);
        getWindow().setNavigationBarColor(0xff0e1016);

        FrameLayout frame = new FrameLayout(this);
        frame.setBackgroundColor(0xff0e1016);
        web = new WebView(this);
        frame.addView(web);
        // Новые Android рисуют окно под строкой состояния и клавиатурой: отступаем сами.
        frame.setOnApplyWindowInsetsListener(new View.OnApplyWindowInsetsListener() {
            @Override
            public WindowInsets onApplyWindowInsets(View view, WindowInsets insets) {
                view.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                        insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
                return insets.consumeSystemWindowInsets();
            }
        });
        setContentView(frame);

        web.setBackgroundColor(0xff0e1016);
        web.getSettings().setJavaScriptEnabled(true);
        web.getSettings().setDomStorageEnabled(true);
        web.getSettings().setAllowContentAccess(false);
        web.getSettings().setUserAgentString(web.getSettings().getUserAgentString() + " MiniScreenApp");
        web.setWebChromeClient(new WebChromeClient()); // без него не работает окно «да/нет»
        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, String url) {
                handle(Uri.parse(url));
                return true; // переходов по ссылкам нет вовсе
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request.isForMainFrame()) web.loadUrl(CONNECT + "?lost=" + prefs.getString("host", ""));
            }
        });

        String host = prefs.getString("host", "");
        web.loadUrl(host.length() > 0 ? page(host) : CONNECT);
    }

    private static String page(String host) {
        return "http://" + host + ":" + PORT + "/";
    }

    private void handle(Uri uri) {
        if (!"miniscreen".equals(uri.getScheme())) return;
        String current = web.getUrl();
        boolean own = current != null && current.startsWith(CONNECT);
        if ("forget".equals(uri.getHost())) {
            prefs.edit().remove("host").apply();
            web.loadUrl(CONNECT);
        } else if (own && "open".equals(uri.getHost())) {
            String host = uri.getQueryParameter("host");
            if (host == null || !HOME.matcher(host).matches()) return;
            prefs.edit().putString("host", host).apply();
            web.loadUrl(page(host));
        } else if (own && "find".equals(uri.getHost())) {
            find();
        }
    }

    /** Спрашивает все адреса своей подсети, где отвечает программа мини-экрана. */
    private void find() {
        if (searching) return;
        searching = true;
        new Thread(new Runnable() {
            @Override
            public void run() {
                final List<String> found = Collections.synchronizedList(new ArrayList<String>());
                ExecutorService pool = Executors.newFixedThreadPool(48);
                try {
                    for (NetworkInterface net : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                        for (InetAddress address : Collections.list(net.getInetAddresses())) {
                            if (!(address instanceof Inet4Address) || !HOME.matcher(address.getHostAddress()).matches()) continue;
                            String own = address.getHostAddress();
                            final String base = own.substring(0, own.lastIndexOf('.') + 1);
                            for (int i = 1; i < 255; i++) {
                                final String host = base + i;
                                pool.execute(new Runnable() {
                                    @Override
                                    public void run() {
                                        if (answers(host)) found.add(host);
                                    }
                                });
                            }
                        }
                    }
                    pool.shutdown();
                    pool.awaitTermination(20, TimeUnit.SECONDS);
                } catch (Exception e) {
                    pool.shutdownNow();
                }
                // В списке только цифры и точки, поэтому его можно вставить в скрипт как есть.
                final StringBuilder list = new StringBuilder();
                synchronized (found) {
                    for (String host : found) list.append('\'').append(host).append("',");
                }
                runOnUiThread(new Runnable() {
                    @Override
                    public void run() {
                        searching = false;
                        String current = web.getUrl();
                        if (current != null && current.startsWith(CONNECT)) web.evaluateJavascript("found([" + list + "])", null);
                    }
                });
            }
        }).start();
    }

    private static boolean answers(String host) {
        HttpURLConnection link = null;
        try {
            link = (HttpURLConnection) new URL(page(host) + "hello").openConnection();
            link.setConnectTimeout(800);
            link.setReadTimeout(1500);
            link.setInstanceFollowRedirects(false);
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(link.getInputStream(), "UTF-8"))) {
                String line = reader.readLine();
                return line != null && line.contains("\"MiniScreen\"");
            }
        } catch (Exception e) {
            return false;
        } finally {
            if (link != null) link.disconnect();
        }
    }
}
