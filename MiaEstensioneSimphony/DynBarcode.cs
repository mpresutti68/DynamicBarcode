using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Remoting.Contexts;
using System.Runtime.Remoting.Messaging;
using System.Text;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Micros.Ops;
using Micros.Ops.Extensibility;
using Micros.Ops.Input;
using Micros.PosCore.ChannelManagementPosting.JSONCheckObjects;
using Micros.PosCore.Extensibility;
using Micros.PosCore.Extensibility.DataStore;
using Micros.PosCore.Extensibility.Ops;
using Micros.PosCore.OperaPosting.CSH;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using static System.Net.Mime.MediaTypeNames;
using static Micros.PosCore.DataStore.DbRecords.DbOrderDevice;

namespace DynBarcode
{
    public class MyConfig
    {
       
        public string CodeforPrice { get; set; }
        public string CodeforWeight { get; set; }
        public int BarcodeStart { get; set; }
        public int BarcodeLenght { get; set; }
        public int PriceStart { get; set; }
        public int PriceLenght { get; set; }
        public int WeightStart { get; set; }
        public int WeightLenght { get; set; }
        public int StampaPeso { get; set; }
        public long CommandPeso { get; set; }
        public long MajorGroup { get; set; }
    }
    
    public class MenuItemInfoCache
    {
        private readonly string _connectionString;
        private readonly Dictionary<string, MenuItemInfo> _items;

        public MenuItemInfoCache(string connectionString)
        {
            _connectionString = connectionString;
            _items = new Dictionary<string, MenuItemInfo>();
        }

        public void Load(int revCtrId, int lungcode)
        {
            _items.Clear();

            string sql = @"
                        WITH RECURSIVE albero AS
(
    SELECT hs.HierStrucID, hs.HierUnitID, 0 AS Livello
    FROM datastore.hierarchy_structure hs
    WHERE hs.ParentHierStrucID IS NULL

    UNION ALL

    SELECT hs.HierStrucID, hs.HierUnitID, a.Livello + 1 AS Livello
    FROM datastore.hierarchy_structure hs
    INNER JOIN albero a 
        ON hs.ParentHierStrucID = a.HierStrucID
),
Livelli AS
(
    SELECT 
        a.HierStrucID,
        nam.StringText AS Nome,
        MAX(a.Livello) OVER (PARTITION BY a.HierUnitID) AS Livello
    FROM albero a
    INNER JOIN datastore.hierarchy_unit hu 
        ON a.HierUnitID = hu.HierUnitID
    INNER JOIN datastore.string_table nam 
        ON hu.NameID = nam.StringNumberID
),
Price AS
(
    SELECT
        mim.ObjectNumber,
        mip.Price, 
        mip.MenuItemDefID,
        mid.MenuItemClassObjNum,
        lvl.HierStrucID,
        lvl.Nome,
        lvl.Livello
    FROM datastore.menu_item_price mip
    LEFT JOIN datastore.menu_item_definition mid 
        ON mip.MenuItemDefID = mid.MenuItemDefID
    LEFT JOIN datastore.menu_item_master mim 
        ON mid.MenuItemMasterID = mim.MenuItemMasterID
    LEFT JOIN Livelli lvl 
        ON mip.HierStrucID = lvl.HierStrucID
    WHERE lvl.HierStrucID NOT IN
    (
        SELECT hs.HierStrucID
        FROM datastore.hierarchy_unit hu
        LEFT JOIN datastore.hierarchy_structure hs 
            ON hu.HierUnitID = hs.HierUnitID
        WHERE hu.RevCtrID IS NOT NULL
          AND hu.RevCtrID <> @RevCtrID
    )
    AND mip.SequenceNum = 1
),
MenuItemClass AS
(
    SELECT 
        mic.ObjectNumber,
        mic.MenuItemClassID,
        mic.OptionBits,
        lvl.HierStrucID,
        lvl.Nome,
        lvl.Livello
    FROM datastore.menu_item_class mic
    LEFT JOIN Livelli lvl 
        ON mic.HierStrucID = lvl.HierStrucID
    WHERE lvl.HierStrucID NOT IN
    (
        SELECT hs.HierStrucID
        FROM datastore.hierarchy_unit hu
        LEFT JOIN datastore.hierarchy_structure hs 
            ON hu.HierUnitID = hs.HierUnitID
        WHERE hu.RevCtrID IS NOT NULL
          AND hu.RevCtrID <> @RevCtrID
    )
),
PriceMax AS
(
    SELECT *,
           ROW_NUMBER() OVER
           (
               PARTITION BY ObjectNumber
               ORDER BY Livello DESC
           ) AS rn
    FROM Price
),
MenuItemClassMax AS
(
    SELECT *,
           ROW_NUMBER() OVER
           (
               PARTITION BY ObjectNumber
               ORDER BY Livello DESC
           ) AS rn
    FROM MenuItemClass
),
MenuItem AS
(
    SELECT
        pmax.ObjectNumber,
        pmax.Price,
        mimax.OptionBits,
        SUBSTRING(mimax.OptionBits, 15, 1) AS isPeso,
        SUBSTRING(mimax.OptionBits, 1, 1) AS isOpen,
        SUBSTRING(mimax.OptionBits, 5, 1) AS isRefReq
    FROM PriceMax pmax
    INNER JOIN MenuItemClassMax mimax 
        ON pmax.MenuItemClassObjNum = mimax.ObjectNumber
    WHERE pmax.rn = 1 
      AND mimax.rn = 1
)
SELECT 
    bac.Code, 
    bac.MiMasterObjNum AS ObjectNumber, 
    mi.Price, 
    mi.isPeso, 
    mi.isOpen,
    mi.isRefreq
FROM datastore.barcode bac
INNER JOIN MenuItem mi 
    ON bac.MiMasterObjNum = mi.ObjectNumber
WHERE bac.HierStrucID = 
(
    SELECT hs.HierStrucID 
    FROM datastore.hierarchy_unit hu
    INNER JOIN datastore.hierarchy_structure hs 
        ON hu.HierUnitID = hs.HierUnitID
    WHERE hu.PropertyID IS NOT NULL
      AND hs.HierID = 1
)
AND bac.IsDeleted = 0
AND bac.MiMasterObjNum IS NOT NULL
AND CHAR_LENGTH(bac.Code) = @lungcode;
                        ";

            using (MySqlConnection conn = new MySqlConnection(_connectionString))
            {
                conn.Open();

                using (MySqlCommand cmd = new MySqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@RevCtrID", revCtrId);
                    cmd.Parameters.AddWithValue("@lungcode", lungcode);

                    using (MySqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            MenuItemInfo item = new MenuItemInfo();

                            item.Code = reader["Code"].ToString();
                            item.ObjectNumber = reader.GetInt32("ObjectNumber");
                            item.Price = reader.GetDecimal("Price");
                            item.IsPeso = reader["isPeso"].ToString();
                            item.IsOpen = reader["isOpen"].ToString();
                            item.IsRefReq = reader["isRefReq"].ToString();

                            if (!_items.ContainsKey(item.Code))
                            {
                                _items.Add(item.Code, item);
                            }
                        }
                    }
                }
            }
        }
        public MenuItemInfo GetByCode(string code)
        {
            if (_items.ContainsKey(code))
                return _items[code];

            return null;
        }

        public class MenuItemInfo
        {
            public string Code { get; set; }
            public int ObjectNumber { get; set; }
            public decimal Price { get; set; }
            public string IsPeso { get; set; }
            public string IsOpen { get; set; }
            public string IsRefReq { get; set; }
        }
    }

    [Export(typeof(OpsExtensibilityApplication))]
        
    public class Application : OpsExtensibilityApplication
    {
        
        private MyConfig _config;
        private MenuItemInfoCache _cache;
        private decimal? _pesoDaBarcode = null;
        private string _connString = "Server=127.0.0.1;Database=datastore;Uid=chkrdy;Pwd=chkrdy1$;";
        private bool _insertbarcode = false;

        [ImportingConstructor]
        public Application(IExecutionContext context)
             : base(context)
        {

            this.OpsSignInEvent += GestioneSignIn;
            this.OpsMiEvent += GestisciMI;
            //this.OpsCommandEvent += GestioneComando;
            //this.OpsMiEvent += GestisciMI;
            this.OpsBarcodePreviewEvent += GestisciInsertBarcode;
            //this.OpsItemSelectedEvent += ItemSelected;
            //this.OpsSelectedItemCompleteQueryEvent += SelectedItemCompleteQuery;
           
        }

        private void LogError(string messaggio)
        {
            try
            {
                string folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string logPath = Path.Combine(folder, "coursemng_errors.log"); string riga = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + messaggio + System.Environment.NewLine;
                File.AppendAllText(logPath, riga);
            }
            catch { /* se non riesce neanche a scrivere il log, lasciamo perdere */ }
        }

        private EventProcessingInstruction GestioneSignIn(object sender, OpsSignInPreviewEventArgs args)
        {
            int rvcId = OpsContext.RvcID;
            
            string json = DataStore.ReadExtensionApplicationContentTextByNameKey(OpsContext.RvcID, ApplicationName, "Config");
                _config = JsonConvert.DeserializeObject<MyConfig>(json);
            try
            { 
                _cache = new MenuItemInfoCache(_connString);
                _cache.Load(rvcId, _config.BarcodeLenght);
            }
            catch (Exception ex)
            {
                OpsContext.ShowMessage("Errore Lettura Articoli");
                OpsContext.ShowMessage(ex.Message);
            }
            return EventProcessingInstruction.Continue;
        }

        private EventProcessingInstruction SelectedItemCompleteQuery(object sender, OpsSelectedItemCompleteQueryEventArgs args)
        {
            //OpsContext.ShowMessage("SelectedItemComplete");
            return EventProcessingInstruction.Continue;
        }

        private EventProcessingInstruction ItemSelected(object sender, OpsItemSelectedEventArgs args)
        {
            //OpsContext.ShowMessage("SelectedItem");
            return EventProcessingInstruction.Continue;
        }

        private EventProcessingInstruction GestioneComando(object sender, OpsCommandEventArgs args)
        {
            string test = args.Name;
            object test1 = args.ReturnContext;
            object test2 = args.Description;
            return EventProcessingInstruction.Continue;

        }
        private EventProcessingInstruction GestisciMI(object sender, OpsMenuItemEventArgs args)
        {
            if (_insertbarcode) return EventProcessingInstruction.Continue;

            if (_config.StampaPeso != 1) return EventProcessingInstruction.Continue;

            if (args.MiMaster.MajGrpObjNum != args.MiMaster.MajGrpObjNum) return EventProcessingInstruction.Continue;

            //Micros.PosCore.Extensibility.DataStore.DbRecords.DbMenuItemClass

            if (args.MiClass.Name.ToString().Contains("@wDYB"))
            {
                decimal? pesoUtente;
                while (true)
                {   
                    pesoUtente = OpsContext.RequestAmountEntry("Inserire il peso", "Articolo a peso");
                    if (pesoUtente != null) break;
                    OpsContext.ShowMessage("E' necessario inserire un valore");
                }

                decimal pesoinserito = pesoUtente.Value;
               
                decimal pesoinserito2 = pesoinserito * 100;
                int peso = (int)pesoinserito2;
                InsertPeso(peso);
                
            }
            return EventProcessingInstruction.Continue;

        }

        /*private EventProcessingInstruction GestisciMI(object sender, OpsMenuItemEventArgs args)
        {
            //OpsContext.ShowMessage("Articolo inserito");

            //menuItem.AddExtensibilityData("LaMiaExtension", "Stato", "Elaborato");
            return EventProcessingInstruction.Continue;
        }*/

        private EventProcessingInstruction GestisciInsertBarcode(object sender, OpsBarcodePreviewEventArgs args)
        {
            string barcode = args.BarcodeString;
            bool codeforWeight=false;
            bool codeforPrice=false;
            bool itemPeso = false;
            //bool itemRefReq = false;
            bool itemOpen = false;

            //OpsContext.ShowMessage(barcode);

            if (barcode.Length != 13)
            {
                OpsContext.ShowMessage("Barcode inserito non valido");
                return EventProcessingInstruction.AbortEvent;
            }

            if (barcode.StartsWith(_config.CodeforWeight))
            {
                codeforWeight = true;
            }
            else if (barcode.StartsWith(_config.CodeforPrice))
            {
                codeforPrice = true;
            }
            else
            {
                return EventProcessingInstruction.Continue;
            }

            string codiceArticolo = barcode.Substring(_config.BarcodeStart, _config.BarcodeLenght);
            decimal pesoDaBarcode = 0;
            decimal prezzoDaBarcode = 0;
            _insertbarcode = true;

            //OpsContext.ShowMessage($"Codice articolo {codiceArticolo}");
            MenuItemInfoCache.MenuItemInfo item = _cache.GetByCode(codiceArticolo);
            //OpsContext.ShowMessage($"ObjectNumber {objectNumber.ToString()}");

            if (item != null)
            {
                itemOpen = (item.IsOpen == "1");
                itemPeso = (item.IsPeso == "1");
                //itemRefReq = (item.IsRefReq == "1");
                // L'articolo è contemporanemente a peso ed open price.
                if (itemPeso)
                {
                    OpsContext.ShowMessage($"gli articoli a peso non sono gestiti. l'Item {codiceArticolo} va modificato");
                    return EventProcessingInstruction.Continue;
                }
                /*if (itemOpen && itemPeso)
                {
                    OpsContext.ShowMessage($"Errore configurazione Item {codiceArticolo}. Non può essere 'A peso' e contemporanemnte 'Open Price'");
                    return EventProcessingInstruction.Continue;
                }
                // l'articolo è a peso ma il codice contiene un prezzo
                if (codeforPrice && itemPeso)
                {
                    OpsContext.ShowMessage($"Errore configurazione. Il codice contiene un prezzo mentre l'Item {codiceArticolo} si aspetta un peso'");
                    return EventProcessingInstruction.Continue;
                }*/
                if (codeforWeight)
                {
                    if (decimal.TryParse(barcode.Substring(_config.WeightStart, _config.WeightLenght), out decimal pesoDec))
                    {
                       pesoDaBarcode = pesoDec / 1000m;
                    }
                    else
                    { 
                        OpsContext.ShowMessage($"Errore formato peso: {barcode.Substring(_config.WeightStart, _config.WeightLenght)}");
                        return EventProcessingInstruction.Continue;
                    }
                }
                if (codeforPrice)
                {
                    if (decimal.TryParse(barcode.Substring(_config.PriceStart, _config.PriceLenght), out decimal prezzoDec))
                    {
                        prezzoDaBarcode = prezzoDec / 100m;
                    }
                    else
                    {
                        OpsContext.ShowMessage($"Errore formato prezzo: {barcode.Substring(_config.PriceStart, _config.PriceLenght)}");
                        return EventProcessingInstruction.Continue;
                    }
                }
            
                string valore = "";
                int peso = 0;

                if (itemOpen)
                {
                    if (codeforPrice)
                    {
                        valore = prezzoDaBarcode.ToString("F2", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "");
                    }
                    else
                    {
                        valore = (pesoDaBarcode * item.Price).ToString("F2", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "");
                        peso = (int)(pesoDaBarcode * 1000);
                    }
                }
                /*else if (itemPeso)
                {
                    valore = pesoDaBarcode.ToString("F2", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "");
                }
                else if (!itemOpen && !itemPeso)
                {
                    valore = "";
                }*/
                InsertArticolo(item.ObjectNumber,valore,peso);

                _insertbarcode = false;
                return EventProcessingInstruction.AbortEvent;
            }

            return EventProcessingInstruction.Continue;
        }


        private void InsertArticolo(int IDarticolo, string valore = "", int peso = 0)
        {
            //  Creazione Comandi
            OpsCommand cmdArticolo = new OpsCommand(OpsCommandType.MenuItem);
            OpsCommand cmdPrezzo = new OpsCommand(OpsCommandType.AsciiData);
            //OpsCommand cmdPeso = new OpsCommand(OpsCommandType.AsciiData);
            OpsCommand cmdEnter = new OpsCommand(OpsCommandType.EnterKey);

            // Configurazione Comandi
            cmdArticolo.Number = IDarticolo;

            if (valore != "")
            {
                cmdPrezzo.Text = valore;
            }
            /*if (peso != "")
            {
                cmdPeso.Text = peso;
            }*/
            // Esecuzione Comandi

            if (valore != "")
            {
                OpsContext.ProcessCommand(cmdPrezzo);
            }
            OpsContext.ProcessCommand(cmdArticolo);
            if (peso != 0 && _config.StampaPeso == 1)
            {
                InsertPeso(peso);
            }
        }
        private void InsertPeso(int peso)
        {
            OpsCommand cmdArtPeso = new OpsCommand(OpsCommandType.MenuItem);
            cmdArtPeso.Number = _config.CommandPeso;
            cmdArtPeso.Text = peso.ToString();
            OpsContext.ProcessCommand(cmdArtPeso);
            }
        }
    
    public class ApplicationFactory : IExtensibilityAssemblyFactory
    {
        public ExtensibilityAssemblyBase Create(IExecutionContext context)
        {
            return new Application(context);
        }

        public void Destroy(ExtensibilityAssemblyBase app)
        {
            app.Destroy();
        }
    }
}