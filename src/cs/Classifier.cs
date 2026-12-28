using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace JspAudit
{
    /// <summary>
    /// 診断を分類する。根拠は ECJ の診断 ID（IProblem の定数名）、Jastow のメッセージ番号（JBWEB）、
    /// 例外の型、または文言の雛形で、「65535」という数字の有無だけでは判断しない。
    /// </summary>
    public static class Classifier
    {
        public const string MethodTooLong = "メソッド長超過";
        public const string StringConstant = "文字列定数の長さ制限";
        public const string ConstantPool = "定数プールの上限";
        public const string ClassStructure = "その他のクラス構造上限";
        public const string Syntax = "構文エラー";
        public const string Dependency = "依存不足・型の解決失敗";
        public const string Tld = "TLD・タグ定義";
        public const string Encoding = "エンコード";
        public const string Include = "取込先の解決失敗";
        public const string Cycle = "取込の循環";
        public const string Semantic = "Java の記述エラー（構文以外）";
        public const string Environment = "環境";
        public const string TagFailure = "参照タグの失敗";
        public const string Abnormal = "タイムアウト・異常終了";
        public const string Unknown = "対応不明";
        public const string Other = "その他";

        private static readonly HashSet<int> TldCodes = new HashSet<int>
        {
            4058, 4064, 4065, 4066, 4067, 4068, 4074, 4075, 4081, 4092, 4108, 4111, 4112, 4113, 4114, 4115, 4125, 4134, 4151, 4154,
            4179, 4180, 4181, 4182, 4192, 4193, 4195, 4197, 4200, 4202, 4203, 4206, 4207, 4208
        };
        private static readonly HashSet<int> DependencyCodes = new HashSet<int> { 4002, 4045, 4063, 4082, 4116, 4117, 4204, 4205 };
        private static readonly HashSet<int> EncodingCodes = new HashSet<int> { 4010, 4011, 4014, 4015, 4016, 4017, 4018, 4059, 4093, 4107, 4163, 4164 };
        private static readonly HashSet<int> IncludeCodes = new HashSet<int> { 4036, 4086, 4087, 4138 };

        /// <summary>
        /// 取り込んだログには診断 ID がないため、ECJ 3.33.0 の文言表（messages.properties）と同じ雛形で照合する。
        /// 値は IProblem の定数名。
        /// </summary>
        private static readonly KeyValuePair<Regex, string>[] Known =
        {
            T(@"The code of method (.+?\(.*?\)) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimit"),
            T(@"The code for the (static initializer) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimitForClinit"),
            T(@"The code of constructor (.+?\(.*?\)) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimitForConstructor"),
            T(@"The code for the (switch table on enum .+?) is exceeding the 65535 bytes limit", "BytecodeExceeds64KLimitForSwitchTable"),
            T(@"String constant is exceeding the limit of 65535 bytes of UTF8 encoding", "StringConstantIsExceedingUtf8Limit"),
            T(@"The type generates a string that requires more than 65535 bytes to encode in Utf8 format in the constant pool", "TooManyBytesForStringConstant"),
            T(@"Too many constants, the constant pool for .+? would exceed 65536 entries", "TooManyConstantsInConstantPool"),
            T(@"Too many methods for type .+?\. Maximum is 65535", "TooManyMethods"),
            T(@"Too many fields for type .+?\. Maximum is 65535", "TooManyFields"),
            T(@"Too many local variables, local variable .+? is exceeding the limit of 65535 words", "TooManyLocalVariableSlots"),
        };

        private static KeyValuePair<Regex, string> T(string pattern, string id)
        {
            return new KeyValuePair<Regex, string>(new Regex(pattern, RegexOptions.CultureInvariant), id);
        }

        /// <summary>文言から診断 ID と対象メソッドを引く（ログ取込用）。該当しなければ null。</summary>
        public static string IdFromText(string message, out string method)
        {
            method = null;
            foreach (KeyValuePair<Regex, string> k in Known)
            {
                Match m = k.Key.Match(message);
                if (!m.Success) { continue; }
                if (m.Groups.Count > 1) { method = m.Groups[1].Value; }
                return k.Value;
            }
            return null;
        }

        public static string FromEcj(string id)
        {
            if (string.IsNullOrEmpty(id)) { return null; }
            string first = id.Split('|')[0];
            if (first.StartsWith("BytecodeExceeds64KLimit", StringComparison.Ordinal)) { return MethodTooLong; }
            switch (first)
            {
                case "StringConstantIsExceedingUtf8Limit":
                case "TooManyBytesForStringConstant": return StringConstant;
                case "TooManyConstantsInConstantPool": return ConstantPool;
                case "TooManyMethods":
                case "TooManyFields":
                case "TooManyArgumentSlots":
                case "TooManyLocalVariableSlots":
                case "TooManySyntheticArgumentSlots":
                case "TooManyParametersForSyntheticMethod":
                case "TooManyArrayDimensions": return ClassStructure;
                case "UndefinedType":
                case "ImportNotFound":
                case "CannotImportPackage": // Jastow の名前環境は、見つからない型をパッケージとして答える
                case "IsClassPathCorrect":
                case "CorruptedSignature":
                case "UndefinedImportedType": return Dependency;
                default: break;
            }
            if (first.StartsWith("Missing", StringComparison.Ordinal) && first.IndexOf("Type", StringComparison.Ordinal) > 0) { return Dependency; }
            if (first.StartsWith("Parsing", StringComparison.Ordinal) || first.StartsWith("Unterminated", StringComparison.Ordinal)
                || first.StartsWith("Invalid", StringComparison.Ordinal) || first == "EndOfSource" || first == "InvalidExpressionAsStatement") { return Syntax; }
            return null;
        }

        /// <summary>診断 1 件を分類し、対処の案内も付ける。</summary>
        public static void Apply(Diagnostic d, string source, string exceptionType)
        {
            string category = FromEcj(d.Id);
            if (category == null && source != "ecj")
            {
                int code = 0;
                foreach (Match m in Regex.Matches(d.Message ?? "", @"JBWEB00(\d{4})"))
                {
                    code = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (code != 4062 && code != 4251) { break; }
                }
                if (TldCodes.Contains(code)) { category = Tld; }
                else if (DependencyCodes.Contains(code)) { category = Dependency; }
                else if (EncodingCodes.Contains(code)) { category = Encoding; }
                else if (IncludeCodes.Contains(code)) { category = Include; }
                else if (code >= 4000) { category = Syntax; }
                if (code > 0 && d.Id == null) { d.Id = "JBWEB00" + code.ToString(CultureInfo.InvariantCulture); }
                string all = (exceptionType ?? "") + " " + (d.Message ?? "");
                if (category == null || code == 4001 || code == 4002)
                {
                    if (all.IndexOf("NoClassDefFoundError", StringComparison.Ordinal) >= 0 || all.IndexOf("ClassNotFoundException", StringComparison.Ordinal) >= 0) { category = Dependency; }
                    else if (all.IndexOf("OutOfMemoryError", StringComparison.Ordinal) >= 0 || all.IndexOf("StackOverflowError", StringComparison.Ordinal) >= 0
                        || all.IndexOf("IOException", StringComparison.Ordinal) >= 0 || all.IndexOf("AccessDenied", StringComparison.Ordinal) >= 0) { category = Environment; }
                    else if (all.IndexOf("CharacterCodingException", StringComparison.Ordinal) >= 0 || all.IndexOf("MalformedInput", StringComparison.Ordinal) >= 0
                        || all.IndexOf("UnsupportedEncoding", StringComparison.Ordinal) >= 0) { category = Encoding; }
                }
            }
            d.Category = category ?? (source == "ecj" ? Semantic : Other);
            if (d.Advice == null) { d.Advice = Advice(d.Category); }
        }

        public static string Advice(string category)
        {
            switch (category)
            {
                case MethodTooLong: return "取込元を分割し、静的 include を jsp:include（動的）へ変える、繰返し部分をタグファイルや Java クラスへ移す、などで 1 メソッドの命令を減らす";
                case StringConstant: return "1 個の文字列定数を分割する（メソッド長とは別の制限）";
                case ConstantPool: return "1 ページに含まれる文字列・参照の種類を減らす（ページを分割する）";
                case ClassStructure: return "JSP 宣言部のフィールド・メソッド・引数の数を減らす";
                case Syntax: return "該当行の JSP / Java の記述を直す";
                case Dependency: return "不足している JAR を「追加依存」に指定して再実行する。製品が提供する型なら、その製品の EAP_HOME を指定する";
                case Tld: return "taglib の uri と TLD の場所を確認する。TLD が別 JAR にあるなら「追加依存」に指定する";
                case Encoding: return "pageEncoding・BOM・web.xml の page-encoding の指定を一致させる";
                case Cycle: return "自分自身を（直接または間接に）取り込む静的 include をなくす";
                case Semantic: return "該当行の Java コードを直す。変数が親ページで宣言される前提の断片なら、親ページの結果を見る";
                case Include: return "取込先のパスと大小文字を確認する。実行時に生成されるファイルなら WAR に含めて再実行する";
                case Environment: return "詳細設定のヒープ上限を上げる、または空き容量を確認して再実行する";
                case TagFailure: return "先に、参照しているタグファイル側の失敗を解消する";
                case Abnormal: return "ログで直前の処理を確認する。WAR 内のタグ検証クラスが外部接続を待つ場合は、その依存を外して再実行する";
                case Unknown: return "対応表（class,jsp）を指定して再取込する";
                default: return "診断の原文と生成 Java を確認する";
            }
        }
    }
}
