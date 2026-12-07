namespace opentuner.ExtraFeatures.BATCWebchat
{
    public class WebChatSettings
    {
        // chat settings        
        public string sigreport_template = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}";
        public string nickname = "NONICK";
        // Dish size added to signal reports ("Dish: 1.2m"); empty = not added.
        public string dish_size = "";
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
