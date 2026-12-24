namespace opentuner.ExtraFeatures.BATCWebchat
{
    public class WebChatSettings
    {
        // chat settings        
        public string sigreport_template = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}";
        public string nickname = "NONICK";
        // Chat channel: blank = the QO-100 wideband chat; else a BATC stream's chat room (its stream name).
        public string chat_room = "";
        public string chat_room_title = "";
        // Dish size added to signal reports ("Dish: 1.2m"); empty = not added.
        public string dish_size = "";
        // Leave messages with a signal report ("SigReport:") out of the transcript.
        public bool hide_sigreports = false;
        public int chat_font_size = 12;
        public int gui_chat_width = 800;
        public int gui_chat_height = 600;
        public int gui_chat_seperator = 220;
        public bool gui_autostart = false;
        public bool gui_autologin = false;
        public int gui_chat_x = 0;
        public int gui_chat_y = 0;
        public int gui_chat_windowstate = 0;
    }
}
