import java.io.InputStream;
import java.io.OutputStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Arrays;
import org.apache.hadoop.conf.Configuration;
import org.apache.hadoop.io.compress.SnappyCodec;
import org.apache.hadoop.util.VersionInfo;

/** Hadoop's own codec: write-hadoop (in) (out), or read-hadoop (compressed) (expected). */
public class HadoopInterop {
    public static void main(String[] args) throws Exception {
        SnappyCodec codec = new SnappyCodec();
        codec.setConf(new Configuration());
        if (args[0].equals("write-hadoop")) {
            try (OutputStream out = codec.createOutputStream(Files.newOutputStream(Path.of(args[2])))) {
                out.write(Files.readAllBytes(Path.of(args[1])));
            }
        } else {
            try (InputStream in = codec.createInputStream(Files.newInputStream(Path.of(args[1])))) {
                if (!Arrays.equals(in.readAllBytes(), Files.readAllBytes(Path.of(args[2])))) {
                    System.err.println("FAILED: the data differs");
                    System.exit(1);
                }
            }
        }
        System.out.println("Hadoop " + VersionInfo.getVersion() + " " + args[0] + " ok");
    }
}
