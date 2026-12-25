using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace DefenderControlRebuild.Core
{
    public enum DefenderState
    {
        Running,
        TurnedOff,
        CannotStart,
        ServiceNotFound,
        Unknown
    }

    public class DefenderStatus
    {
        public DefenderState State = DefenderState.Unknown;
        public string Detail = string.Empty;

        public bool ServiceExists;
        public bool ServiceRunning;
        public bool ServiceDisabled;
        public bool ServicePending;
        public uint ServiceStartType;
        public uint ServiceState;

        public bool RealTimeProtectionOff;
        public bool TamperProtectionOn;

        /// <summary>Key into the language table (02..05).</summary>
        public string StatusKey
        {
            get
            {
                switch (State)
                {
                    case DefenderState.Running: return "02";
                    case DefenderState.TurnedOff: return "03";
                    case DefenderState.CannotStart: return "04";
                    case DefenderState.ServiceNotFound: return "05";
                    default: return "04";
                }
            }
        }

        /// <summary>Exit code used by /q, matching the four UI states.</summary>
        public int ExitCode
        {
            get
            {
                switch (State)
                {
                    case DefenderState.Running: return 0;
                    case DefenderState.TurnedOff: return 1;
                    case DefenderState.CannotStart: return 2;
                    case DefenderState.ServiceNotFound: return 3;
                    default: return 4;
                }
            }
        }

        public string StateName
        {
            get
            {
                switch (State)
                {
                    case DefenderState.Running: return "Running";
                    case DefenderState.TurnedOff: return "TurnedOff";
                    case DefenderState.CannotStart: return "CannotStart";
                    case DefenderState.ServiceNotFound: return "ServiceNotFound";
                    default: return "Unknown";
                }
            }
        }
    }

    [XmlRoot("DefenderOperationResult")]
    public class OperationResult
    {
        public bool Success;
        public string Summary = string.Empty;
        public List<string> Steps = new List<string>();

        public void Add(string step)
        {
            Steps.Add(step);
            Logger.Log(step);
        }

        public void Save(string path)
        {
            XmlWriterSettings ws = new XmlWriterSettings();
            ws.Indent = true;
            ws.Encoding = new UTF8Encoding(false);
            using (XmlWriter writer = XmlWriter.Create(path, ws))
            {
                XmlSerializer ser = new XmlSerializer(typeof(OperationResult));
                ser.Serialize(writer, this);
            }
        }

        public static OperationResult Load(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            {
                XmlSerializer ser = new XmlSerializer(typeof(OperationResult));
                return (OperationResult)ser.Deserialize(fs);
            }
        }
    }
}
