using System;
using System.ComponentModel.Composition;
using System.Globalization;
using System.IO;
using System.Reflection;
using Micros.Ops;
using Micros.Ops.Extensibility;
using Micros.PosCore.Extensibility;
using Micros.PosCore.Extensibility.Ops;
using Newtonsoft.Json;

namespace DynBarcode
{
    [Export(typeof(OpsExtensibilityApplication))]
    public class Application : OpsExtensibilityApplication
    {
        private MyConfig _config;
        private MenuItemInfoCache _cache;
        private bool _insertbarcode = false;

        [ImportingConstructor]
        public Application(IExecutionContext context)
            : base(context)
        {
            OpsSignInEvent += GestioneSignIn;
            OpsMiEvent += GestisciMI;
            OpsBarcodePreviewEvent += GestisciInsertBarcode;
        }

        [ExtensibilityMethod]
        public void Status()
        {
            Version version = Assembly.GetExecutingAssembly().GetName().Version;
            OpsContext.ShowMessage($"{ApplicationName} - Versione: {version?.ToString() ?? "N/D"}");
        }

        private static void LogError(string messaggio)
        {
            try
            {
                string folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string logPath = Path.Combine(folder, "dynbarcode_errors.log");
                string riga = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {messaggio}{System.Environment.NewLine}";
                File.AppendAllText(logPath, riga);
            }
            catch
            {
                // Ignora errori di scrittura log
            }
        }

        private EventProcessingInstruction GestioneSignIn(object sender, OpsSignInPreviewEventArgs args)
        {
            int rvcId = OpsContext.RvcID;

            try
            {
                string json = DataStore.ReadExtensionApplicationContentTextByNameKey(rvcId, ApplicationName, "Config");
                _config = JsonConvert.DeserializeObject<MyConfig>(json);
                if (_config == null)
                {
                    OpsContext.ShowMessage("Configurazione DynamicBarcode non trovata o non valida");
                    return EventProcessingInstruction.Continue;
                }

                _cache = new MenuItemInfoCache();
                _cache.Load(DataStore, rvcId);
            }
            catch (Exception ex)
            {
                LogError(ex.ToString());
                OpsContext.ShowMessage("Errore Lettura Articoli");
                OpsContext.ShowMessage(ex.Message);
            }

            return EventProcessingInstruction.Continue;
        }

        private EventProcessingInstruction GestisciMI(object sender, OpsMenuItemEventArgs args)
        {
            if (_insertbarcode || _config == null) return EventProcessingInstruction.Continue;

            if (_config.StampaPeso != 1) return EventProcessingInstruction.Continue;

            if (_config.MajorGroup > 0 && args.MiMaster.MajGrpObjNum != _config.MajorGroup)
                return EventProcessingInstruction.Continue;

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

        private static bool TryExtractSubstring(string source, int start, int length, out string result)
        {
            result = null;
            if (string.IsNullOrEmpty(source) || start < 0 || length <= 0 || start + length > source.Length)
                return false;

            result = source.Substring(start, length);
            return true;
        }

        private EventProcessingInstruction GestisciInsertBarcode(object sender, OpsBarcodePreviewEventArgs args)
        {
            string barcode = args.BarcodeString;

            if (string.IsNullOrEmpty(barcode) || barcode.Length != 13)
            {
                OpsContext.ShowMessage("Barcode inserito non valido");
                return EventProcessingInstruction.AbortEvent;
            }

            if (_config == null || _cache == null)
            {
                return EventProcessingInstruction.Continue;
            }

            bool codeforWeight = !string.IsNullOrEmpty(_config.CodeforWeight) && barcode.StartsWith(_config.CodeforWeight);
            bool codeforPrice = !codeforWeight && !string.IsNullOrEmpty(_config.CodeforPrice) && barcode.StartsWith(_config.CodeforPrice);

            if (!codeforWeight && !codeforPrice)
            {
                return EventProcessingInstruction.Continue;
            }

            if (!TryExtractSubstring(barcode, _config.BarcodeStart, _config.BarcodeLenght, out string codiceArticolo))
            {
                OpsContext.ShowMessage("Configurazione BarcodeStart/BarcodeLenght non valida");
                return EventProcessingInstruction.Continue;
            }

            MenuItemInfoCache.MenuItemInfo item = _cache.GetOrLoadByCode(DataStore, OpsContext.RvcID, codiceArticolo);
            if (item == null)
            {
                return EventProcessingInstruction.Continue;
            }

            bool itemOpen = item.IsOpen;
            bool itemPeso = item.IsPeso;

            if (itemPeso)
            {
                OpsContext.ShowMessage($"gli articoli a peso non sono gestiti. l'Item {codiceArticolo} va modificato");
                return EventProcessingInstruction.Continue;
            }

            decimal pesoDaBarcode = 0;
            decimal prezzoDaBarcode = 0;

            if (codeforWeight)
            {
                if (TryExtractSubstring(barcode, _config.WeightStart, _config.WeightLenght, out string weightStr) &&
                    decimal.TryParse(weightStr, out decimal pesoDec))
                {
                    pesoDaBarcode = pesoDec / 1000m;
                }
                else
                {
                    OpsContext.ShowMessage($"Errore formato peso: {weightStr}");
                    return EventProcessingInstruction.Continue;
                }
            }

            if (codeforPrice)
            {
                if (TryExtractSubstring(barcode, _config.PriceStart, _config.PriceLenght, out string priceStr) &&
                    decimal.TryParse(priceStr, out decimal prezzoDec))
                {
                    prezzoDaBarcode = prezzoDec / 100m;
                }
                else
                {
                    OpsContext.ShowMessage($"Errore formato prezzo: {priceStr}");
                    return EventProcessingInstruction.Continue;
                }
            }

            string valore = "";
            int peso = 0;

            if (itemOpen)
            {
                if (codeforPrice)
                {
                    valore = prezzoDaBarcode.ToString("F2", CultureInfo.InvariantCulture).Replace(".", "");
                }
                else
                {
                    valore = (pesoDaBarcode * item.Price).ToString("F2", CultureInfo.InvariantCulture).Replace(".", "");
                    peso = (int)(pesoDaBarcode * 1000);
                }
            }

            _insertbarcode = true;
            try
            {
                InsertArticolo(item.ObjectNumber, valore, peso);
            }
            finally
            {
                _insertbarcode = false;
            }

            return EventProcessingInstruction.AbortEvent;
        }

        private void InsertArticolo(int idArticolo, string valore = "", int peso = 0)
        {
            OpsCommand cmdArticolo = new OpsCommand(OpsCommandType.MenuItem)
            {
                Number = idArticolo
            };

            if (!string.IsNullOrEmpty(valore))
            {
                OpsCommand cmdPrezzo = new OpsCommand(OpsCommandType.AsciiData)
                {
                    Text = valore
                };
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
            OpsCommand cmdArtPeso = new OpsCommand(OpsCommandType.MenuItem)
            {
                Number = _config.CommandPeso,
                Text = peso.ToString()
            };
            OpsContext.ProcessCommand(cmdArtPeso);
        }
    }
}
