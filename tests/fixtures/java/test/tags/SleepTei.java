package test.tags;

import jakarta.servlet.jsp.tagext.TagData;
import jakarta.servlet.jsp.tagext.TagExtraInfo;

/** 応答しない検証クラスの代わり。制限時間による打切りを確かめるために使う。 */
public class SleepTei extends TagExtraInfo {
    @Override
    public boolean isValid(TagData data) {
        try {
            Thread.sleep(600_000L);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
        return true;
    }
}
