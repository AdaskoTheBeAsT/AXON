//! Procedural derive macro `#[derive(AxonRow)]` generating zero-reflection, SIMD-accelerated
//! `AxonWrite`, `AxonRead<'a>`, and `AxonColumnar<'a>` codecs at compile time.

use proc_macro::TokenStream;
use proc_macro2::TokenStream as TokenStream2;
use quote::{format_ident, quote};
use syn::{
    Data, DeriveInput, Fields, GenericArgument, GenericParam, Lifetime, PathArguments, Type,
    parse_macro_input,
};

struct FieldInfo {
    ident: syn::Ident,
    wire_name: String,
    ty: Type,
    kind: FieldKind,
    is_option: bool,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum FieldKind {
    BorrowedStr,
    CowStr,
    String,
    Bytes,
    I8,
    I16,
    I32,
    I64,
    Isize,
    U8,
    U16,
    U32,
    U64,
    Usize,
    F32,
    F64,
    Bool,
    Timestamp,
    Decimal,
    Other,
}

impl FieldKind {
    fn axon_type_char(self) -> char {
        match self {
            Self::BorrowedStr | Self::CowStr | Self::String | Self::Bytes | Self::Other => 'S',
            Self::I8
            | Self::I16
            | Self::I32
            | Self::I64
            | Self::Isize
            | Self::U8
            | Self::U16
            | Self::U32
            | Self::U64
            | Self::Usize => 'I',
            Self::F32 | Self::F64 => 'F',
            Self::Bool => 'B',
            Self::Timestamp => 'T',
            Self::Decimal => 'D',
        }
    }

    fn estimated_bytes(self) -> usize {
        match self {
            Self::BorrowedStr | Self::CowStr | Self::String => 20,
            Self::Bytes => 24,
            Self::I8 | Self::U8 => 4,
            Self::I16 | Self::U16 => 6,
            Self::I32 | Self::U32 => 10,
            Self::I64 | Self::U64 | Self::Isize | Self::Usize => 14,
            Self::F32 => 12,
            Self::F64 => 16,
            Self::Bool => 1,
            Self::Timestamp => 20,
            Self::Decimal => 12,
            Self::Other => 16,
        }
    }

    fn binary_kind_tokens(self) -> TokenStream2 {
        match self {
            Self::BorrowedStr | Self::CowStr | Self::String | Self::Bytes | Self::Other => {
                quote!(::axon_parser::binary::BinaryTypeKind::String)
            }
            Self::I8 => quote!(::axon_parser::binary::BinaryTypeKind::SByte),
            Self::I16 => quote!(::axon_parser::binary::BinaryTypeKind::Int16),
            Self::I32 => quote!(::axon_parser::binary::BinaryTypeKind::Int32),
            Self::I64 | Self::Isize => quote!(::axon_parser::binary::BinaryTypeKind::Int64),
            Self::U8 => quote!(::axon_parser::binary::BinaryTypeKind::Byte),
            Self::U16 => quote!(::axon_parser::binary::BinaryTypeKind::UInt16),
            Self::U32 => quote!(::axon_parser::binary::BinaryTypeKind::UInt32),
            Self::U64 | Self::Usize => quote!(::axon_parser::binary::BinaryTypeKind::UInt64),
            Self::F32 => quote!(::axon_parser::binary::BinaryTypeKind::Float),
            Self::F64 => quote!(::axon_parser::binary::BinaryTypeKind::Double),
            Self::Bool => quote!(::axon_parser::binary::BinaryTypeKind::Boolean),
            Self::Timestamp => quote!(::axon_parser::binary::BinaryTypeKind::DateTime),
            Self::Decimal => quote!(::axon_parser::binary::BinaryTypeKind::Decimal),
        }
    }
}

/// Derives `AxonWrite`, `AxonRead<'a>`, and `AxonColumnar<'a>` for named structs.
///
/// Supported attributes:
/// - `#[axon(name = "CustomBlockName")]` on the struct
/// - `#[axon(rename = "wire_col_name")]` on a field
/// - `#[axon(skip)]` on a field (must implement `Default`)
#[proc_macro_derive(AxonRow, attributes(axon))]
pub fn derive_axon_row(input: TokenStream) -> TokenStream {
    let input = parse_macro_input!(input as DeriveInput);
    match expand_derive_axon_row(&input) {
        Ok(ts) => ts.into(),
        Err(e) => e.to_compile_error().into(),
    }
}

fn expand_derive_axon_row(input: &DeriveInput) -> syn::Result<TokenStream2> { // NOSONAR - S3776: proc-macro code generator
    let struct_ident = &input.ident;
    let mut schema_name = struct_ident.to_string();

    for attr in &input.attrs {
        if attr.path().is_ident("axon") {
            attr.parse_nested_meta(|meta| {
                if meta.path.is_ident("name") {
                    let lit: syn::LitStr = meta.value()?.parse()?;
                    schema_name = lit.value();
                    Ok(())
                } else {
                    Err(meta.error("Unsupported #[axon(...)] container attribute"))
                }
            })?;
        }
    }

    let fields_named = match &input.data {
        Data::Struct(ds) => match &ds.fields {
            Fields::Named(n) => &n.named,
            _ => {
                return Err(syn::Error::new_spanned(
                    struct_ident,
                    "#[derive(AxonRow)] only supports structs with named fields",
                ));
            }
        },
        _ => {
            return Err(syn::Error::new_spanned(
                struct_ident,
                "#[derive(AxonRow)] can only be derived for structs",
            ));
        }
    };

    let mut active_fields = Vec::new();
    let mut skipped_fields = Vec::new();

    for field in fields_named {
        let ident = field.ident.clone().unwrap();
        let mut wire_name = ident.to_string();
        let mut skip = false;

        for attr in &field.attrs {
            if attr.path().is_ident("axon") {
                attr.parse_nested_meta(|meta| {
                    if meta.path.is_ident("rename") {
                        let lit: syn::LitStr = meta.value()?.parse()?;
                        wire_name = lit.value();
                        Ok(())
                    } else if meta.path.is_ident("skip") {
                        skip = true;
                        Ok(())
                    } else {
                        Err(meta.error("Unsupported #[axon(...)] field attribute"))
                    }
                })?;
            }
        }

        if skip {
            skipped_fields.push(ident);
            continue;
        }

        let (is_option, inner_ty) = unwrap_option(&field.ty);
        let kind = classify_type(inner_ty);
        active_fields.push(FieldInfo {
            ident,
            wire_name,
            ty: field.ty.clone(),
            kind,
            is_option,
        });
    }

    let field_count = active_fields.len();

    // Build compile-time static header suffix: `(f0:T,f1:T?,...)\n`
    let mut suffix = String::from("(");
    let mut est_row_bytes = field_count + 1;
    for (idx, f) in active_fields.iter().enumerate() {
        if idx > 0 {
            suffix.push(',');
        }
        suffix.push_str(&f.wire_name);
        suffix.push(':');
        suffix.push(f.kind.axon_type_char());
        if f.is_option {
            suffix.push('?');
        }
        est_row_bytes += f.kind.estimated_bytes();
    }
    suffix.push_str(")\n");
    let suffix_lit = syn::LitByteStr::new(suffix.as_bytes(), proc_macro2::Span::call_site());

    // Handle struct generics & optional borrow lifetime (e.g., `struct EmployeeRef<'a>`)
    let (impl_generics, ty_generics, where_clause) = input.generics.split_for_impl();
    let struct_lifetime: Option<Lifetime> = input.generics.params.iter().find_map(|p| match p {
        GenericParam::Lifetime(lp) => Some(lp.lifetime.clone()),
        _ => None,
    });

    let read_lt: Lifetime = struct_lifetime
        .clone()
        .unwrap_or_else(|| Lifetime::new("'__axon", proc_macro2::Span::call_site()));

    let read_impl_generics = if struct_lifetime.is_some() {
        quote!(#impl_generics)
    } else {
        quote!(<#read_lt>)
    };

    // --- 1. AxonWrite impl ---
    let write_stmts: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| {
            let ident = &f.ident;
            let is_first = i == 0;
            let is_only = field_count == 1;
            let delim_stmt = if i > 0 {
                quote!(w.write_byte(DELIM);)
            } else {
                quote!()
            };
            quote! {
                #delim_stmt
                ::axon_parser::traits::AxonField::write_axon::<DELIM>(&self.#ident, w, #is_first, #is_only);
            }
        })
        .collect();

    let axon_write_impl = quote! {
        impl #impl_generics ::axon_parser::traits::AxonWrite for #struct_ident #ty_generics #where_clause {
            const SCHEMA_NAME: &'static str = #schema_name;
            const FIELDS_SUFFIX: &'static [u8] = #suffix_lit;
            const FIELD_COUNT: usize = #field_count;
            const ESTIMATED_ROW_BYTES: usize = #est_row_bytes;

            #[inline(always)]
            fn write_row<const DELIM: u8>(&self, w: &mut ::axon_parser::writer::AxonWriter<'_>) {
                #(#write_stmts)*
            }
        }
    };

    // --- 2. AxonRead<'a> impl ---
    let field_names: Vec<&str> = active_fields.iter().map(|f| f.wire_name.as_str()).collect();
    let fast_parse_lets: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| {
            let ident = &f.ident;
            let ty = &f.ty;
            let name = &f.wire_name;
            quote! {
                let #ident = <#ty as ::axon_parser::traits::AxonField<#read_lt>>::parse_clean::<TRUSTED_UTF8>(
                    reader.fast_slice(#i),
                    base_date,
                    #name,
                    strict,
                )?;
            }
        })
        .collect();

    let slow_parse_lets: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| {
            let ident = &f.ident;
            let ty = &f.ty;
            let name = &f.wire_name;
            quote! {
                let #ident = match reader.next_cell(strict)? {
                    Some(cell) => <#ty as ::axon_parser::traits::AxonField<#read_lt>>::parse_cell(
                        cell.bytes,
                        cell.quoted,
                        base_date,
                        #name,
                        strict,
                    )?,
                    None => {
                        if strict {
                            return Err(::axon_parser::AxonError::ColumnCountMismatch {
                                schema: schema.name.clone(),
                                expected: #field_count,
                                actual: #i,
                            });
                        }
                        ::core::default::Default::default()
                    }
                };
            }
        })
        .collect();

    let mapped_inits: Vec<TokenStream2> = active_fields
        .iter()
        .map(|f| {
            let var = format_ident!("__f_{}", f.ident);
            let ty = &f.ty;
            quote!(let mut #var: #ty = ::core::default::Default::default();)
        })
        .collect();

    let mapped_arms: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| {
            let var = format_ident!("__f_{}", f.ident);
            let ty = &f.ty;
            let name = &f.wire_name;
            quote! {
                Some(#i) => {
                    #var = <#ty as ::axon_parser::traits::AxonField<#read_lt>>::parse_cell(
                        cell.bytes,
                        cell.quoted,
                        base_date,
                        #name,
                        strict,
                    )?;
                }
            }
        })
        .collect();

    let construct_fields: Vec<TokenStream2> = active_fields
        .iter()
        .map(|f| {
            let ident = &f.ident;
            quote!(#ident)
        })
        .collect();
    let construct_mapped_fields: Vec<TokenStream2> = active_fields
        .iter()
        .map(|f| {
            let ident = &f.ident;
            let var = format_ident!("__f_{}", f.ident);
            quote!(#ident: #var)
        })
        .collect();
    let construct_skipped: Vec<TokenStream2> = skipped_fields
        .iter()
        .map(|ident| quote!(#ident: ::core::default::Default::default()))
        .collect();

    let axon_read_impl = quote! {
        impl #read_impl_generics ::axon_parser::traits::AxonRead<#read_lt> for #struct_ident #ty_generics #where_clause {
            const SCHEMA_NAME: &'static str = #schema_name;
            const FIELD_NAMES: &'static [&'static str] = &[#(#field_names),*];

            #[inline(always)]
            fn read_row_positional<const DELIM: u8, const TRUSTED_UTF8: bool>(
                reader: &mut ::axon_parser::reader::RowReader<#read_lt, DELIM>,
                schema: &::axon_parser::Schema,
                strict: bool,
            ) -> ::axon_parser::Result<Self> {
                let base_date = schema.base_date;
                if reader.is_fast_path() {
                    let fc = reader.fast_field_count().unwrap_or(0);
                    if fc == #field_count {
                        #(#fast_parse_lets)*
                        return Ok(Self {
                            #(#construct_fields,)*
                            #(#construct_skipped,)*
                        });
                    }
                    if strict {
                        return Err(::axon_parser::AxonError::ColumnCountMismatch {
                            schema: schema.name.clone(),
                            expected: #field_count,
                            actual: fc,
                        });
                    }
                }

                #(#slow_parse_lets)*
                if strict && reader.remaining_count(strict)? > 0 {
                    return Err(::axon_parser::AxonError::ColumnCountMismatch {
                        schema: schema.name.clone(),
                        expected: #field_count,
                        actual: #field_count + 1,
                    });
                }
                Ok(Self {
                    #(#construct_fields,)*
                    #(#construct_skipped,)*
                })
            }

            fn read_row_mapped<const DELIM: u8>(
                reader: &mut ::axon_parser::reader::RowReader<#read_lt, DELIM>,
                col_map: &[Option<usize>],
                schema: &::axon_parser::Schema,
                strict: bool,
            ) -> ::axon_parser::Result<Self> {
                let base_date = schema.base_date;
                #(#mapped_inits)*
                for &target in col_map {
                    let Some(cell) = reader.next_cell(strict)? else {
                        if strict {
                            return Err(::axon_parser::AxonError::ColumnCountMismatch {
                                schema: schema.name.clone(),
                                expected: col_map.len(),
                                actual: 0,
                            });
                        }
                        break;
                    };
                    match target {
                        #(#mapped_arms)*
                        _ => {}
                    }
                }
                if strict && reader.remaining_count(strict)? > 0 {
                    return Err(::axon_parser::AxonError::ColumnCountMismatch {
                        schema: schema.name.clone(),
                        expected: col_map.len(),
                        actual: col_map.len() + 1,
                    });
                }
                Ok(Self {
                    #(#construct_mapped_fields,)*
                    #(#construct_skipped,)*
                })
            }
        }
    };

    // --- 3. AxonColumnar<'a> impl (Binary v3 Columnar) ---
    let col_flag_stmts: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| gen_inspect_col_flag(i, f))
        .collect();
    let col_header_writes: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| {
            let name = &f.wire_name;
            let kind = f.kind.binary_kind_tokens();
            quote! {
                w.write_utf8_str(#name);
                w.write_u8(#kind as u8);
                w.write_u8(__col_flags[#i]);
            }
        })
        .collect();
    let col_data_writes: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| gen_write_column(i, f))
        .collect();
    let col_read_arms: Vec<TokenStream2> = active_fields
        .iter()
        .enumerate()
        .map(|(i, f)| gen_read_column_arm(i, f))
        .collect();
    let construct_default_fields: Vec<TokenStream2> = active_fields
        .iter()
        .map(|f| {
            let ident = &f.ident;
            quote!(#ident: ::core::default::Default::default())
        })
        .collect();

    let axon_columnar_impl = quote! {
        impl #read_impl_generics ::axon_parser::traits::AxonColumnar<#read_lt> for #struct_ident #ty_generics #where_clause {
            const ESTIMATED_BINARY_ROW_BYTES: usize = #est_row_bytes;

            fn write_binary_v3_body(items: &[Self], w: &mut ::axon_parser::binary::BinaryWriter<'_>) {
                let mut __col_flags = [0u8; #field_count];
                #(#col_flag_stmts)*

                w.write_utf8_str(#schema_name);
                w.write_var_u32(#field_count as u32);
                #(#col_header_writes)*
                w.write_var_u32(items.len() as u32);
                #(#col_data_writes)*
            }

            fn read_binary_v3_body(
                r: &mut ::axon_parser::binary::BinaryReader<#read_lt>,
            ) -> ::axon_parser::Result<Vec<Self>> {
                let _type_name = r.read_utf8_str()?;
                let col_count = r.read_var_u32()? as usize;
                let mut col_meta = Vec::with_capacity(col_count);
                for _ in 0..col_count {
                    let cname = r.read_utf8_str()?;
                    let ckind = ::axon_parser::binary::BinaryTypeKind::from_u8(r.read_u8()?)?;
                    let cflags = r.read_u8()?;
                    let target = <Self as ::axon_parser::traits::AxonRead<#read_lt>>::FIELD_NAMES
                        .iter()
                        .position(|&n| n.eq_ignore_ascii_case(cname));
                    col_meta.push((target, ckind, cflags));
                }
                let row_count = r.read_var_u32()? as usize;
                let mut items: Vec<Self> = (0..row_count)
                    .map(|_| Self {
                        #(#construct_default_fields,)*
                        #(#construct_skipped,)*
                    })
                    .collect();

                for (target, ckind, cflags) in col_meta {
                    match target {
                        #(#col_read_arms)*
                        _ => r.skip_column(ckind, row_count, cflags)?,
                    }
                }
                Ok(items)
            }
        }
    };

    Ok(quote! {
        #axon_write_impl
        #axon_read_impl
        #axon_columnar_impl
    })
}

fn gen_inspect_col_flag(idx: usize, f: &FieldInfo) -> TokenStream2 {
    let ident = &f.ident;
    match f.kind {
        FieldKind::I32 | FieldKind::I64 | FieldKind::Isize => {
            if f.is_option {
                quote! {
                    let mut fl = ::axon_parser::binary::COL_FLAG_DELTA_ENCODED;
                    if items.iter().any(|x| x.#ident.is_none()) {
                        fl |= ::axon_parser::binary::COL_FLAG_HAS_NULLS;
                    }
                    __col_flags[#idx] = fl;
                }
            } else {
                quote!(__col_flags[#idx] = ::axon_parser::binary::COL_FLAG_DELTA_ENCODED;)
            }
        }
        FieldKind::Timestamp => {
            if f.is_option {
                quote! {
                    __col_flags[#idx] = ::axon_parser::binary::inspect_timestamp_col_flags(
                        items.iter().map(|x| x.#ident)
                    );
                }
            } else {
                quote! {
                    __col_flags[#idx] = ::axon_parser::binary::inspect_timestamp_col_flags(
                        items.iter().map(|x| Some(x.#ident))
                    );
                }
            }
        }
        _ => {
            if f.is_option {
                quote! {
                    if items.iter().any(|x| x.#ident.is_none()) {
                        __col_flags[#idx] = ::axon_parser::binary::COL_FLAG_HAS_NULLS;
                    }
                }
            } else {
                quote!(__col_flags[#idx] = 0;)
            }
        }
    }
}

fn gen_write_column(idx: usize, f: &FieldInfo) -> TokenStream2 {
    let ident = &f.ident;
    let null_mask_write = if f.is_option {
        quote! {
            let has_nulls = (__col_flags[#idx] & ::axon_parser::binary::COL_FLAG_HAS_NULLS) != 0;
            if has_nulls {
                let mask = w.reserve_zeroed(::axon_parser::binary::bitmask_byte_len(items.len()));
                for (i, item) in items.iter().enumerate() {
                    if item.#ident.is_none() {
                        ::axon_parser::binary::set_bit(mask, i);
                    }
                }
            }
        }
    } else {
        quote!()
    };

    match f.kind {
        FieldKind::Bool => {
            if f.is_option {
                quote! {
                    #null_mask_write
                    let present = items.iter().filter(|x| x.#ident.is_some()).count();
                    let bits = w.reserve_zeroed(::axon_parser::binary::bitmask_byte_len(present));
                    let mut p = 0usize;
                    for item in items {
                        if let Some(v) = item.#ident {
                            if v { ::axon_parser::binary::set_bit(bits, p); }
                            p += 1;
                        }
                    }
                }
            } else {
                quote! {
                    let bits = w.reserve_zeroed(::axon_parser::binary::bitmask_byte_len(items.len()));
                    for (i, item) in items.iter().enumerate() {
                        if item.#ident { ::axon_parser::binary::set_bit(bits, i); }
                    }
                }
            }
        }
        FieldKind::I32 | FieldKind::I64 | FieldKind::Isize => {
            if f.is_option {
                quote! {
                    #null_mask_write
                    let mut prev = 0i64;
                    for item in items {
                        if let Some(v) = item.#ident {
                            let cur = v as i64;
                            w.write_zigzag_i64(cur.wrapping_sub(prev));
                            prev = cur;
                        }
                    }
                }
            } else {
                quote! {
                    let mut prev = 0i64;
                    for item in items {
                        let cur = item.#ident as i64;
                        w.write_zigzag_i64(cur.wrapping_sub(prev));
                        prev = cur;
                    }
                }
            }
        }
        FieldKind::Timestamp => {
            if f.is_option {
                quote! {
                    ::axon_parser::binary::write_timestamp_col(
                        w,
                        items.iter().map(|x| x.#ident),
                        items.len(),
                        __col_flags[#idx],
                    );
                }
            } else {
                quote! {
                    ::axon_parser::binary::write_timestamp_col(
                        w,
                        items.iter().map(|x| Some(x.#ident)),
                        items.len(),
                        __col_flags[#idx],
                    );
                }
            }
        }
        FieldKind::BorrowedStr | FieldKind::CowStr | FieldKind::String => {
            if f.is_option {
                quote! {
                    #null_mask_write
                    for item in items {
                        if let Some(ref s) = item.#ident {
                            w.write_utf8_str(s.as_ref());
                        }
                    }
                }
            } else {
                quote! {
                    for item in items {
                        w.write_utf8_str(item.#ident.as_ref());
                    }
                }
            }
        }
        FieldKind::Bytes => {
            if f.is_option {
                quote! {
                    #null_mask_write
                    let mut b64 = Vec::new();
                    for item in items {
                        if let Some(ref b) = item.#ident {
                            b64.clear();
                            ::axon_parser::fast_num::encode_base64_into(b, &mut b64);
                            w.write_var_u32(b64.len() as u32);
                            w.write_bytes(&b64);
                        }
                    }
                }
            } else {
                quote! {
                    let mut b64 = Vec::new();
                    for item in items {
                        b64.clear();
                        ::axon_parser::fast_num::encode_base64_into(&item.#ident, &mut b64);
                        w.write_var_u32(b64.len() as u32);
                        w.write_bytes(&b64);
                    }
                }
            }
        }
        _ => {
            let write_scalar = match f.kind {
                FieldKind::I8 => quote!(w.write_i8(v)),
                FieldKind::I16 => quote!(w.write_i16(v)),
                FieldKind::U8 => quote!(w.write_u8(v)),
                FieldKind::U16 => quote!(w.write_u16(v)),
                FieldKind::U32 => quote!(w.write_u32(v)),
                FieldKind::U64 | FieldKind::Usize => quote!(w.write_u64(v as u64)),
                FieldKind::F32 => quote!(w.write_f32(v)),
                FieldKind::F64 => quote!(w.write_f64(v)),
                FieldKind::Decimal => quote!(w.write_decimal(v)),
                _ => quote!(w.write_utf8_str("")),
            };
            if f.is_option {
                quote! {
                    #null_mask_write
                    for item in items {
                        if let Some(v) = item.#ident {
                            #write_scalar;
                        }
                    }
                }
            } else {
                quote! {
                    for item in items {
                        let v = item.#ident;
                        #write_scalar;
                    }
                }
            }
        }
    }
}

fn gen_read_column_arm(idx: usize, f: &FieldInfo) -> TokenStream2 {
    let ident = &f.ident;
    let assign = |val_expr: TokenStream2| -> TokenStream2 {
        if f.is_option {
            quote!(item.#ident = Some(#val_expr);)
        } else {
            quote!(item.#ident = #val_expr;)
        }
    };
    let assign_null = if f.is_option {
        quote!(item.#ident = None;)
    } else {
        quote!(item.#ident = ::core::default::Default::default();)
    };

    match f.kind {
        FieldKind::Bool => {
            let set_val = assign(quote!(::axon_parser::binary::get_bit(bits, p)));
            quote! {
                Some(#idx) => {
                    let has_nulls = (cflags & ::axon_parser::binary::COL_FLAG_HAS_NULLS) != 0;
                    let null_mask = if has_nulls {
                        r.read_slice(::axon_parser::binary::bitmask_byte_len(row_count))?
                    } else { &[] };
                    let present = if has_nulls {
                        ::axon_parser::binary::count_present_bits(null_mask, row_count)
                    } else { row_count };
                    let bits = r.read_slice(::axon_parser::binary::bitmask_byte_len(present))?;
                    let mut p = 0usize;
                    for (i, item) in items.iter_mut().enumerate() {
                        if has_nulls && ::axon_parser::binary::get_bit(null_mask, i) {
                            #assign_null
                        } else {
                            #set_val
                            p += 1;
                        }
                    }
                }
            }
        }
        FieldKind::I32 | FieldKind::I64 | FieldKind::Isize => {
            let cast_expr = match f.kind {
                FieldKind::I32 => quote!(prev as i32),
                FieldKind::Isize => quote!(prev as isize),
                _ => quote!(prev),
            };
            let raw_read = match f.kind {
                FieldKind::I32 => quote!(r.read_i32()? as i64),
                _ => quote!(r.read_i64()?),
            };
            let set_val = assign(cast_expr);
            quote! {
                Some(#idx) => {
                    let has_nulls = (cflags & ::axon_parser::binary::COL_FLAG_HAS_NULLS) != 0;
                    let delta = (cflags & ::axon_parser::binary::COL_FLAG_DELTA_ENCODED) != 0;
                    let null_mask = if has_nulls {
                        r.read_slice(::axon_parser::binary::bitmask_byte_len(row_count))?
                    } else { &[] };
                    let mut prev = 0i64;
                    for (i, item) in items.iter_mut().enumerate() {
                        if has_nulls && ::axon_parser::binary::get_bit(null_mask, i) {
                            #assign_null
                        } else {
                            if delta {
                                prev = prev.wrapping_add(r.read_zigzag_i64()?);
                            } else {
                                prev = #raw_read;
                            }
                            #set_val
                        }
                    }
                }
            }
        }
        FieldKind::Timestamp => {
            let body = if f.is_option {
                quote!(items[i].#ident = val;)
            } else {
                quote!(items[i].#ident = val.unwrap_or_default();)
            };
            quote! {
                Some(#idx) => {
                    ::axon_parser::binary::read_timestamp_col_into(r, row_count, cflags, |i, val| {
                        #body
                    })?;
                }
            }
        }
        FieldKind::BorrowedStr => {
            let set_val = assign(quote!(r.read_utf8_str()?));
            gen_simple_read_loop(idx, set_val, assign_null)
        }
        FieldKind::CowStr => {
            let set_val = assign(quote!(::std::borrow::Cow::Borrowed(r.read_utf8_str()?)));
            gen_simple_read_loop(idx, set_val, assign_null)
        }
        FieldKind::String => {
            let set_val = assign(quote!(r.read_utf8_str()?.to_owned()));
            gen_simple_read_loop(idx, set_val, assign_null)
        }
        FieldKind::Bytes => {
            let set_val = assign(quote!({
                let s = r.read_utf8_str()?;
                ::axon_parser::fast_num::decode_base64(s.as_bytes()).unwrap_or_default()
            }));
            gen_simple_read_loop(idx, set_val, assign_null)
        }
        _ => {
            let read_expr = match f.kind {
                FieldKind::I8 => quote!(r.read_i8()?),
                FieldKind::I16 => quote!(r.read_i16()?),
                FieldKind::U8 => quote!(r.read_u8()?),
                FieldKind::U16 => quote!(r.read_u16()?),
                FieldKind::U32 => quote!(r.read_u32()?),
                FieldKind::U64 => quote!(r.read_u64()?),
                FieldKind::Usize => quote!(r.read_u64()? as usize),
                FieldKind::F32 => quote!(r.read_f32()?),
                FieldKind::F64 => quote!(r.read_f64()?),
                FieldKind::Decimal => quote!(r.read_decimal()?),
                _ => quote!({ let _ = r.read_utf8_str()?; ::core::default::Default::default() }),
            };
            let set_val = assign(read_expr);
            gen_simple_read_loop(idx, set_val, assign_null)
        }
    }
}

fn gen_simple_read_loop(idx: usize, set_val: TokenStream2, assign_null: TokenStream2) -> TokenStream2 {
    quote! {
        Some(#idx) => {
            let has_nulls = (cflags & ::axon_parser::binary::COL_FLAG_HAS_NULLS) != 0;
            let null_mask = if has_nulls {
                r.read_slice(::axon_parser::binary::bitmask_byte_len(row_count))?
            } else { &[] };
            for (i, item) in items.iter_mut().enumerate() {
                if has_nulls && ::axon_parser::binary::get_bit(null_mask, i) {
                    #assign_null
                } else {
                    #set_val
                }
            }
        }
    }
}

fn unwrap_option(ty: &Type) -> (bool, &Type) {
    if let Type::Path(tp) = ty {
        if let Some(seg) = tp.path.segments.last() {
            if seg.ident == "Option" {
                if let PathArguments::AngleBracketed(ab) = &seg.arguments {
                    if let Some(GenericArgument::Type(inner)) = ab.args.first() {
                        return (true, inner);
                    }
                }
            }
        }
    }
    (false, ty)
}

fn classify_type(ty: &Type) -> FieldKind {
    match ty {
        Type::Reference(r) => {
            if let Type::Path(tp) = &*r.elem {
                if tp.path.is_ident("str") {
                    return FieldKind::BorrowedStr;
                }
            }
            FieldKind::Other
        }
        Type::Path(tp) => {
            let Some(seg) = tp.path.segments.last() else {
                return FieldKind::Other;
            };
            match seg.ident.to_string().as_str() {
                "String" => FieldKind::String,
                "Cow" => FieldKind::CowStr,
                "Vec" => {
                    if let PathArguments::AngleBracketed(ab) = &seg.arguments {
                        if let Some(GenericArgument::Type(Type::Path(inner))) = ab.args.first() {
                            if inner.path.is_ident("u8") {
                                return FieldKind::Bytes;
                            }
                        }
                    }
                    FieldKind::Other
                }
                "i8" => FieldKind::I8,
                "i16" => FieldKind::I16,
                "i32" => FieldKind::I32,
                "i64" => FieldKind::I64,
                "isize" => FieldKind::Isize,
                "u8" => FieldKind::U8,
                "u16" => FieldKind::U16,
                "u32" => FieldKind::U32,
                "u64" => FieldKind::U64,
                "usize" => FieldKind::Usize,
                "f32" => FieldKind::F32,
                "f64" => FieldKind::F64,
                "bool" => FieldKind::Bool,
                "AxonTimestamp" => FieldKind::Timestamp,
                "AxonDecimal" => FieldKind::Decimal,
                _ => FieldKind::Other,
            }
        }
        _ => FieldKind::Other,
    }
}
